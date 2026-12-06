using System;
using System.Collections.Generic;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>Stable invariant violation codes (WM-07, WM-09).</summary>
    public static class WorldViolationCode
    {
        public const string SceneScopeMismatch = "SCENE_SCOPE_MISMATCH";
        public const string DuplicateId = "DUPLICATE_ID";
        public const string DedupFloorAboveRevision = "DEDUP_FLOOR_ABOVE_REVISION";
        public const string DanglingOwner = "DANGLING_OWNER";
        public const string OwnerKindMismatch = "OWNER_KIND_MISMATCH";
        public const string OwnershipCycle = "OWNERSHIP_CYCLE";
        public const string DanglingReference = "DANGLING_REFERENCE";
        public const string ReferenceKindMismatch = "REFERENCE_KIND_MISMATCH";
        public const string CrossSceneReference = "CROSS_SCENE_REFERENCE";
        public const string DegenerateWallSegment = "DEGENERATE_WALL_SEGMENT";
        public const string WallNodeLevelMismatch = "WALL_NODE_LEVEL_MISMATCH";
        public const string AttachmentCycle = "ATTACHMENT_CYCLE";
    }

    public sealed class WorldViolation
    {
        public WorldViolation(string code, EntityId scopeId, EntityId entityId, string detail)
        {
            Code = code;
            ScopeId = scopeId;
            EntityId = entityId;
            Detail = detail;
        }

        public string Code { get; }
        public EntityId ScopeId { get; }
        public EntityId EntityId { get; }

        /// <summary>Machine-readable detail (field or role name, other ID); UI must not parse it.</summary>
        public string Detail { get; }

        public override string ToString() => Code + " " + EntityId + (Detail == null ? "" : " (" + Detail + ")");
    }

    /// <summary>
    /// Domain invariants of a project snapshot that do not need geometry (WM-07, WM-09). Geometry and support
    /// rules (GEO/STR) are separate rule sets. Results are sorted (code, scope, entity, detail) so the same
    /// snapshot always produces the same diagnostics. A snapshot that fails here must not be committed and,
    /// when loaded, opens read-only.
    /// </summary>
    public static class WorldInvariants
    {
        /// <summary>Allowed owner kinds by entity kind (WM-02; terrain per DATA_CONTRACTS). Kinds not listed are not restricted.</summary>
        private static readonly Dictionary<string, string[]> OwnerKinds = new Dictionary<string, string[]>
        {
            { EntityKinds.Building, new[] { EntityKinds.Property } },
            { EntityKinds.Level, new[] { EntityKinds.Building } },
            { EntityKinds.Foundation, new[] { EntityKinds.Building } },
            { EntityKinds.WallNode, new[] { EntityKinds.Level } },
            { EntityKinds.WallSegment, new[] { EntityKinds.Level } },
            { EntityKinds.Opening, new[] { EntityKinds.WallSegment } },
            { EntityKinds.Slab, new[] { EntityKinds.Level } },
            { EntityKinds.Roof, new[] { EntityKinds.Building } },
            { EntityKinds.Object, new[] { EntityKinds.Property } },
            { EntityKinds.RoomMetadata, new[] { EntityKinds.Level } },
            { EntityKinds.Terrain, new[] { EntityKinds.Property } },
            { EntityKinds.TerrainChunk, new[] { EntityKinds.Terrain } },
        };

        /// <summary>Required target kind per reference role.</summary>
        private static readonly Dictionary<string, string> ReferenceKinds = new Dictionary<string, string>
        {
            { ReferenceRoles.StartNode, EntityKinds.WallNode },
            { ReferenceRoles.EndNode, EntityKinds.WallNode },
            { ReferenceRoles.Level, EntityKinds.Level },
            { ReferenceRoles.Terrain, EntityKinds.Terrain },
        };

        public static IReadOnlyList<WorldViolation> Check(ProjectState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var v = new List<WorldViolation>();

            if (state.Scene.ScopeId != state.WorldId)
                v.Add(new WorldViolation(WorldViolationCode.SceneScopeMismatch, state.Scene.ScopeId, state.WorldId, "scene.worldId"));
            if (state.DedupFloorRevision > state.Revision)
                v.Add(new WorldViolation(WorldViolationCode.DedupFloorAboveRevision, state.WorldId, state.WorldId, "dedupFloorRevision"));

            CheckUniqueIds(state, v);

            // Which scene each entity lives in, for cross-scene detection.
            var homeScene = new Dictionary<EntityId, EntityId>();
            foreach (var scene in state.AllScenes())
                foreach (var e in scene.Entities)
                    if (!homeScene.ContainsKey(e.Id)) homeScene.Add(e.Id, scene.ScopeId);

            foreach (var scene in state.AllScenes()) CheckScene(scene, homeScene, v);

            v.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.Code, b.Code);
                if (c == 0) c = a.ScopeId.CompareTo(b.ScopeId);
                if (c == 0) c = a.EntityId.CompareTo(b.EntityId);
                if (c == 0) c = string.CompareOrdinal(a.Detail, b.Detail);
                return c;
            });
            return v;
        }

        private static void CheckUniqueIds(ProjectState state, List<WorldViolation> v)
        {
            var seen = new HashSet<EntityId>();
            var reported = new HashSet<EntityId>();
            void Add(EntityId scope, EntityId id, string what)
            {
                if (!seen.Add(id) && reported.Add(id))
                    v.Add(new WorldViolation(WorldViolationCode.DuplicateId, scope, id, what));
            }

            // Root and order scopes are distinct (WM-09); the personal scene's scope equals the root ID.
            seen.Add(state.WorldId);
            foreach (var o in state.Orders) Add(o.Scene.ScopeId, o.Scene.ScopeId, "scope");
            foreach (var scene in state.AllScenes())
            {
                foreach (var e in scene.Entities) Add(scene.ScopeId, e.Id, "entity");
                foreach (var id in scene.InventoryIds) Add(scene.ScopeId, id, "inventory");
            }
        }

        private static void CheckScene(Scene scene, Dictionary<EntityId, EntityId> homeScene, List<WorldViolation> v)
        {
            var byId = new Dictionary<EntityId, WorldEntity>();
            foreach (var e in scene.Entities)
                if (!byId.ContainsKey(e.Id)) byId.Add(e.Id, e);

            foreach (var e in scene.Entities)
            {
                CheckOwner(scene, e, byId, homeScene, v);
                foreach (var r in e.References) CheckReference(scene, e, r, byId, homeScene, v);

                if (e.Kind == EntityKinds.WallSegment)
                {
                    var start = e.Reference(ReferenceRoles.StartNode);
                    var end = e.Reference(ReferenceRoles.EndNode);
                    if (start == end)
                        v.Add(new WorldViolation(WorldViolationCode.DegenerateWallSegment, scene.ScopeId, e.Id, null));
                    foreach (var nodeId in new[] { start, end })
                        if (byId.TryGetValue(nodeId, out var node) && node.Kind == EntityKinds.WallNode && node.OwnerId != e.OwnerId)
                            v.Add(new WorldViolation(WorldViolationCode.WallNodeLevelMismatch, scene.ScopeId, e.Id, nodeId.ToString()));
                }
            }

            CheckChains(scene, byId, v, owner: true);
            CheckChains(scene, byId, v, owner: false);
        }

        private static void CheckOwner(Scene scene, WorldEntity e, Dictionary<EntityId, WorldEntity> byId,
            Dictionary<EntityId, EntityId> homeScene, List<WorldViolation> v)
        {
            if (e.OwnerId == scene.ScopeId)
            {
                // Only a property (or data this version does not interpret) hangs directly off the scene.
                if (e.IsKnownKind && e.Kind != EntityKinds.Property && e.Kind != EntityKinds.Extension)
                    v.Add(new WorldViolation(WorldViolationCode.OwnerKindMismatch, scene.ScopeId, e.Id, "scene"));
                return;
            }
            if (!byId.TryGetValue(e.OwnerId, out var owner))
            {
                bool elsewhere = homeScene.ContainsKey(e.OwnerId);
                v.Add(new WorldViolation(elsewhere ? WorldViolationCode.CrossSceneReference : WorldViolationCode.DanglingOwner,
                    scene.ScopeId, e.Id, "ownerId"));
                return;
            }
            if (e.Kind == EntityKinds.Property)
            {
                v.Add(new WorldViolation(WorldViolationCode.OwnerKindMismatch, scene.ScopeId, e.Id, owner.Kind));
                return;
            }
            if (OwnerKinds.TryGetValue(e.Kind, out var allowed) && Array.IndexOf(allowed, owner.Kind) < 0)
                v.Add(new WorldViolation(WorldViolationCode.OwnerKindMismatch, scene.ScopeId, e.Id, owner.Kind));
        }

        private static void CheckReference(Scene scene, WorldEntity e, EntityReference r, Dictionary<EntityId, WorldEntity> byId,
            Dictionary<EntityId, EntityId> homeScene, List<WorldViolation> v)
        {
            if (!byId.TryGetValue(r.Target, out var target))
            {
                bool elsewhere = homeScene.ContainsKey(r.Target);
                v.Add(new WorldViolation(elsewhere ? WorldViolationCode.CrossSceneReference : WorldViolationCode.DanglingReference,
                    scene.ScopeId, e.Id, r.Role));
                return;
            }
            if (ReferenceKinds.TryGetValue(r.Role, out var kind) && target.Kind != kind)
                v.Add(new WorldViolation(WorldViolationCode.ReferenceKindMismatch, scene.ScopeId, e.Id, r.Role));
        }

        /// <summary>
        /// Ownership chains must end at the scene scope; attachment chains must end at an entity without a host.
        /// Iterative walk with colouring (no recursion), each entity visited once: O(n).
        /// </summary>
        private static void CheckChains(Scene scene, Dictionary<EntityId, WorldEntity> byId, List<WorldViolation> v, bool owner)
        {
            var state = new Dictionary<EntityId, int>(); // 1 = on current path, 2 = done
            var path = new List<EntityId>();
            foreach (var start in scene.Entities)
            {
                if (state.ContainsKey(start.Id)) continue;
                path.Clear();
                var cur = start;
                while (cur != null)
                {
                    if (state.TryGetValue(cur.Id, out int s))
                    {
                        if (s == 1)
                        {
                            // Report every member of the cycle once.
                            int from = path.IndexOf(cur.Id);
                            for (int i = from; i < path.Count; i++)
                                v.Add(new WorldViolation(owner ? WorldViolationCode.OwnershipCycle : WorldViolationCode.AttachmentCycle,
                                    scene.ScopeId, path[i], null));
                        }
                        break;
                    }
                    state[cur.Id] = 1;
                    path.Add(cur.Id);
                    var next = owner ? cur.OwnerId : cur.Reference(ReferenceRoles.AttachmentHost);
                    if (next.IsEmpty || !byId.TryGetValue(next, out var nextEntity)) break;
                    cur = nextEntity;
                }
                foreach (var id in path) state[id] = 2;
            }
        }
    }
}
