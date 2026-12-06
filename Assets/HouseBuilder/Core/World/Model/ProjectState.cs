using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>One scene of the project root: the personal home or an isolated order scene (WM-09).</summary>
    public sealed class Scene
    {
        internal Scene(EntityId scopeId, IReadOnlyList<WorldEntity> entities, IReadOnlyList<EntityId> inventoryIds, DataValue data)
        {
            ScopeId = scopeId;
            Entities = entities;
            InventoryIds = inventoryIds;
            Data = data;
        }

        /// <summary>scene.worldId: equals the root worldId for the personal home, its own ID for an order.</summary>
        public EntityId ScopeId { get; }

        /// <summary>Entities in stored order.</summary>
        public IReadOnlyList<WorldEntity> Entities { get; }

        /// <summary>Inventory entryIds and instanceIds held in this scene (they share the root ID space).</summary>
        public IReadOnlyList<EntityId> InventoryIds { get; }

        public DataValue Data { get; }
    }

    public sealed class OrderSceneRef
    {
        internal OrderSceneRef(EntityId orderId, Scene scene)
        {
            OrderId = orderId;
            Scene = scene;
        }

        public EntityId OrderId { get; }
        public Scene Scene { get; }
    }

    /// <summary>
    /// Project root snapshot (WorldState, WM-01; DATA_CONTRACTS "WorldState / project aggregate").
    /// Immutable. The typed fields are a view; <see cref="Data"/> is the authoritative content and
    /// is what gets saved, so fields this version does not understand survive a round-trip.
    /// </summary>
    public sealed class ProjectState
    {
        public const int SupportedSchemaVersion = 1;

        internal ProjectState(EntityId worldId, ulong revision, ulong dedupFloorRevision, string modeId, Scene scene,
            IReadOnlyList<OrderSceneRef> orders, DataValue data)
        {
            WorldId = worldId;
            Revision = revision;
            DedupFloorRevision = dedupFloorRevision;
            ModeId = modeId;
            Scene = scene;
            Orders = orders;
            Data = data;
        }

        public EntityId WorldId { get; }
        public ulong Revision { get; }
        public ulong DedupFloorRevision { get; }
        public string ModeId { get; }
        public Scene Scene { get; }
        public IReadOnlyList<OrderSceneRef> Orders { get; }
        public DataValue Data { get; }

        /// <summary>The personal scene followed by order scenes in stored order.</summary>
        public IEnumerable<Scene> AllScenes()
        {
            yield return Scene;
            foreach (var o in Orders) yield return o.Scene;
        }

        public string ToCanonicalJson() => CanonicalJson.Write(Data);

        /// <summary>
        /// Copy with the personal scene's entity list replaced. Entities are written sorted by ID so the
        /// stored order never depends on how a planner produced them (WM-01 deterministic order).
        /// The result is re-decoded, so it is exactly what a later load would see.
        /// </summary>
        public ProjectState WithSceneEntities(IEnumerable<DataValue> entities)
        {
            var list = new List<DataValue>(entities);
            list.Sort((a, b) => string.CompareOrdinal(a.Get("entityId")?.String, b.Get("entityId")?.String));
            var scene = Scene.Data.With("entities", DataValue.Array(list));
            var result = ProjectStateCodec.Decode(Data.With("scene", scene));
            if (!result.IsOk) throw new InvalidOperationException(result.Error.ToString());
            return result.Value;
        }
    }
}
