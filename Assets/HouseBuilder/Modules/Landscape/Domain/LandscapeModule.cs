using System;
using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Catalog;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Landscape.Domain
{
    public static class LandscapeError
    {
        public const string PropertyNotFound = "PROPERTY_NOT_FOUND";
        public const string InvalidPropertyBoundary = "PROPERTY_BOUNDARY_INVALID";
        public const string OutsideProperty = "OUTSIDE_PROPERTY";
        public const string InvalidRegion = "REGION_INVALID";
        public const string InvalidPolyline = "POLYLINE_INVALID";
        public const string DefinitionNotFound = "DEFINITION_NOT_FOUND";
        public const string DefinitionKindMismatch = "DEFINITION_KIND_MISMATCH";
    }

    /// <summary>
    /// IMP-13 Landscape module (LAND-09 MVP, flat plot): paint ground, build path, build fence. Each yard element is an
    /// extension entity owned by the property, so it is saved, undone, migrated and remapped like any other entity.
    /// Widths come from the pinned catalog definition (game.landscape.linear_profile component), never from the command.
    /// <see cref="YardContainmentRule"/> checks the full footprint against the property boundary on every commit
    /// (LAND-T01/T02/T16/T17), including later changes to the boundary itself.
    /// </summary>
    public sealed class LandscapeModule : ICommandModule
    {
        public const string ModuleId = "game.landscape";
        public const string Version = "1.0.0";
        public const string PaintGround = "game.landscape.paint_ground";
        public const string BuildPath = "game.landscape.build_path";
        public const string BuildFence = "game.landscape.build_fence";
        public const string GroundRegionType = "game.landscape.ground_region";
        public const string PathType = "game.landscape.path";
        public const string FenceType = "game.landscape.fence";
        public const string LinearProfile = "game.landscape.linear_profile";
        public const string GroundKind = "game.landscape.ground";
        public const string PathKind = "game.landscape.path";
        public const string FenceKind = "game.landscape.fence";

        /// <param name="catalog">Active catalog, read at planning time (a new catalog applies to the next command).</param>
        public LandscapeModule(Func<ContentCatalog> catalog)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            Planners = new ICommandPlanner[]
            {
                new PaintGroundPlanner(catalog), new LinearPlanner(BuildPath, PathType, PathKind, catalog),
                new LinearPlanner(BuildFence, FenceType, FenceKind, catalog),
            };
        }

        public ModuleManifest Manifest { get; } = new ModuleManifest(ModuleId, Version, "^1.0.0",
            componentTypes: new[] { LinearProfile }, commandTypes: new[] { PaintGround, BuildPath, BuildFence });

        public IReadOnlyList<IComponentCodec> Codecs { get; } = new IComponentCodec[] { new LinearProfileCodec() };
        public IReadOnlyList<ICommandPlanner> Planners { get; }
        public IReadOnlyList<IProjectRule> Rules { get; } = new IProjectRule[] { new YardContainmentRule() };

        // ---- shared helpers

        internal static KeyValuePair<string, DataValue> M(string k, DataValue v) => new KeyValuePair<string, DataValue>(k, v);

        internal static Scene FindProperty(ProjectState state, EntityId id, out WorldEntity property)
        {
            foreach (var scene in state.AllScenes())
                foreach (var e in scene.Entities)
                    if (e.Id == id)
                    {
                        property = e.Kind == EntityKinds.Property ? e : null;
                        return property == null ? null : scene;
                    }
            property = null;
            return null;
        }

        internal static bool TryPoints(DataValue list, int min, out List<Point2> points)
        {
            points = new List<Point2>();
            if (list == null || list.Kind != DataKind.Array || list.Items.Count < min || list.Items.Count > 4096) return false;
            foreach (var item in list.Items)
            {
                if (item?.Kind != DataKind.Object || !DecimalText.TryParseInt64(item.Get("xMm")?.String, out var x) ||
                    !DecimalText.TryParseInt64(item.Get("zMm")?.String, out var z)) return false;
                var p = new Point2(x, z);
                if (!ExactMath.InRange(p)) return false;
                points.Add(p);
            }
            return true;
        }

        internal static bool TryBoundary(WorldEntity property, out List<Point2> ring) =>
            TryPoints(property.Data.Get("boundaryPolygon"), 3, out ring) && PolygonRules.IsSimpleRing(ring);

        internal static DataValue Extension(EntityId id, EntityId owner, string typeId, DataValue payload) => DataValue.Object(new[]
        {
            M("entityId", DataValue.Of(id.ToString())),
            M("kind", DataValue.Of(EntityKinds.Extension)),
            M("ownerId", DataValue.Of(owner.ToString())),
            M("typeId", DataValue.Of(typeId)),
            M("schemaVersion", DataValue.Of(1)),
            M("payload", payload),
            M("components", DataValue.Array(new DataValue[0])),
        });

        internal static bool TryRef(DataValue v, out DefinitionRef r)
        {
            r = default;
            if (v?.Kind != DataKind.Object || v.Get("id")?.Kind != DataKind.String || v.Get("version")?.Kind != DataKind.Integer) return false;
            long ver = v.Get("version").Integer;
            if (!ModuleManifest.IsNamespacedId(v.Get("id").String) || ver < 1 || ver > int.MaxValue) return false;
            r = new DefinitionRef(v.Get("id").String, (int)ver);
            return true;
        }

        internal static PlanResult ResolveDefinition(Func<ContentCatalog> catalog, DefinitionRef r, string kind, out Definition definition)
        {
            if (!catalog().TryResolve(r, out definition)) return PlanResult.Fail(LandscapeError.DefinitionNotFound, r.ToString());
            if (definition.KindId != kind) return PlanResult.Fail(LandscapeError.DefinitionKindMismatch, r + ":" + definition.KindId);
            return null;
        }
    }

    /// <summary>game.landscape.linear_profile v1 {"widthMm": "&lt;positive decimal&gt;"} on path/fence definitions.</summary>
    public sealed class LinearProfileCodec : IComponentCodec
    {
        public string TypeId => LandscapeModule.LinearProfile;
        public int CurrentVersion => 1;
        public DataValue MigrateStep(int fromVersion, DataValue payload) => null;

        public string Validate(DataValue payload) =>
            DecimalText.TryParseInt64(payload.Get("widthMm")?.String, out var w) && w > 0 && w <= 100_000 ? null : "INVALID_WIDTH";

        public static long Width(Definition d)
        {
            foreach (var c in d.Components)
                if (c.TypeId == LandscapeModule.LinearProfile && DecimalText.TryParseInt64(c.Payload.Get("widthMm")?.String, out var w)) return w;
            return -1;
        }
    }

    /// <summary>
    /// game.landscape.paint_ground v1. "whole": one region replacing every existing ground region of the property.
    /// "polygon": a simple ring inside the property, painted over earlier regions (higher layer wins).
    /// </summary>
    public sealed class PaintGroundPlanner : ICommandPlanner
    {
        private readonly Func<ContentCatalog> _catalog;

        public PaintGroundPlanner(Func<ContentCatalog> catalog) { _catalog = catalog; }

        public string TypeId => LandscapeModule.PaintGround;
        public string OwnerModuleId => LandscapeModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || !EntityId.TryParse(p.Get("propertyId")?.String, out var propertyId) ||
                !LandscapeModule.TryRef(p.Get("materialDefinitionRef"), out var material) || p.Get("region")?.Kind != DataKind.Object)
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = LandscapeModule.FindProperty(snapshot, propertyId, out var property);
            if (scene == null) return PlanResult.Fail(LandscapeError.PropertyNotFound, null, propertyId);
            var fail = LandscapeModule.ResolveDefinition(_catalog, material, LandscapeModule.GroundKind, out _);
            if (fail != null) return fail;

            var region = p.Get("region");
            string kind = region.Get("kind")?.String;
            var changes = new List<RecordChange>();
            long layer = 0;
            foreach (var e in scene.Entities)
            {
                if (e.Kind != EntityKinds.Extension || e.OwnerId != propertyId || e.Data.Get("typeId")?.String != LandscapeModule.GroundRegionType) continue;
                if (kind == "whole")
                    changes.Add(Change(scene, e.Id, e.Data, null));
                else if (DecimalText.TryParseInt64(e.Data.Get("payload")?.Get("layer")?.String, out var l) && l >= layer)
                    layer = l + 1;
            }
            if (kind == "polygon")
            {
                if (region.Members.Count != 2 || !LandscapeModule.TryPoints(region.Get("vertices"), 3, out var ring) || !PolygonRules.IsSimpleRing(ring))
                    return PlanResult.Fail(LandscapeError.InvalidRegion);
            }
            else if (kind != "whole" || region.Members.Count != 1)
            {
                return PlanResult.Fail(LandscapeError.InvalidRegion);
            }

            var id = context.NewId("ground");
            var payload = DataValue.Object(new[]
            {
                LandscapeModule.M("materialDefinitionRef", p.Get("materialDefinitionRef")),
                LandscapeModule.M("region", region),
                LandscapeModule.M("layer", DataValue.Of(DecimalText.Format(layer))),
            });
            changes.Add(Change(scene, id, null, LandscapeModule.Extension(id, propertyId, LandscapeModule.GroundRegionType, payload)));
            return PlanResult.Ok(changes);
        }

        internal static RecordChange Change(Scene scene, EntityId id, DataValue before, DataValue after) =>
            new RecordChange(scene.ScopeId, LandscapeModule.ModuleId, ChangeSet.EntitiesCollection, id, before, after);
    }

    /// <summary>
    /// game.landscape.build_path / build_fence v1: a simple polyline (at least two points, no zero-length segments) whose
    /// width comes from the pinned definition. Stored with the resolved width so later catalog changes do not move it.
    /// </summary>
    public sealed class LinearPlanner : ICommandPlanner
    {
        private readonly string _entityType;
        private readonly string _definitionKind;
        private readonly Func<ContentCatalog> _catalog;

        public LinearPlanner(string typeId, string entityType, string definitionKind, Func<ContentCatalog> catalog)
        {
            TypeId = typeId;
            _entityType = entityType;
            _definitionKind = definitionKind;
            _catalog = catalog;
        }

        public string TypeId { get; }
        public string OwnerModuleId => LandscapeModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || !EntityId.TryParse(p.Get("propertyId")?.String, out var propertyId) ||
                !LandscapeModule.TryRef(p.Get("definitionRef"), out var reference))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            if (!LandscapeModule.TryPoints(p.Get("points"), 2, out var points)) return PlanResult.Fail(LandscapeError.InvalidPolyline, "points");
            for (int i = 0; i + 1 < points.Count; i++)
                if (points[i] == points[i + 1]) return PlanResult.Fail(LandscapeError.InvalidPolyline, "zero_length_segment");
            var scene = LandscapeModule.FindProperty(snapshot, propertyId, out _);
            if (scene == null) return PlanResult.Fail(LandscapeError.PropertyNotFound, null, propertyId);
            var fail = LandscapeModule.ResolveDefinition(_catalog, reference, _definitionKind, out var definition);
            if (fail != null) return fail;
            long width = LinearProfileCodec.Width(definition);
            if (width <= 0) return PlanResult.Fail(LandscapeError.DefinitionKindMismatch, reference + ":no_linear_profile");

            var id = context.NewId(_entityType);
            var payload = DataValue.Object(new[]
            {
                LandscapeModule.M("definitionRef", p.Get("definitionRef")),
                LandscapeModule.M("points", p.Get("points")),
                LandscapeModule.M("widthMm", DataValue.Of(DecimalText.Format(width))),
            });
            return PlanResult.Ok(new[] { PaintGroundPlanner.Change(scene, id, null, LandscapeModule.Extension(id, propertyId, _entityType, payload)) });
        }
    }

    /// <summary>
    /// Every yard element of a touched property must lie entirely inside its boundary: ground polygons as areas,
    /// paths and fences as polylines widened by their width (LAND-T01/T02/T16/T17). Runs when a yard element or the
    /// property itself changes, so shrinking a plot cannot leave a path hanging outside.
    /// </summary>
    public sealed class YardContainmentRule : IProjectRule
    {
        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            var properties = new SortedSet<EntityId>();
            foreach (var c in changes.Changes)
            {
                if (c.CollectionId != ChangeSet.EntitiesCollection) continue;
                foreach (var side in new[] { c.Before, c.After })
                {
                    if (side == null || side.Kind != DataKind.Object) continue;
                    if (side.Get("kind")?.String == EntityKinds.Property) properties.Add(c.RecordId);
                    else if (side.Get("kind")?.String == EntityKinds.Extension && IsYard(side.Get("typeId")?.String) &&
                             EntityId.TryParse(side.Get("ownerId")?.String, out var owner)) properties.Add(owner);
                }
            }
            var result = new List<Diagnostic>();
            foreach (var propertyId in properties)
            {
                var scene = LandscapeModule.FindProperty(proposed, propertyId, out var property);
                if (scene == null) continue; // removed property: ownership invariants report orphans
                if (!LandscapeModule.TryBoundary(property, out var ring))
                {
                    result.Add(new Diagnostic(LandscapeError.InvalidPropertyBoundary, new[] { propertyId }));
                    continue;
                }
                foreach (var e in scene.Entities)
                {
                    if (e.Kind != EntityKinds.Extension || e.OwnerId != propertyId) continue;
                    string type = e.Data.Get("typeId")?.String;
                    if (!IsYard(type)) continue;
                    var payload = e.Data.Get("payload");
                    bool inside;
                    if (type == LandscapeModule.GroundRegionType)
                    {
                        var region = payload?.Get("region");
                        inside = region?.Get("kind")?.String == "whole" ||
                                 LandscapeModule.TryPoints(region?.Get("vertices"), 3, out var poly) && Containment.PathInside(poly, true, ring);
                    }
                    else
                    {
                        inside = LandscapeModule.TryPoints(payload?.Get("points"), 2, out var line) &&
                                 DecimalText.TryParseInt64(payload.Get("widthMm")?.String, out var w) && w > 0 &&
                                 Containment.BufferedPolylineInside(line, w, ring);
                    }
                    if (!inside) result.Add(new Diagnostic(LandscapeError.OutsideProperty, new[] { e.Id }, type));
                }
            }
            return result;
        }

        private static bool IsYard(string typeId) =>
            typeId == LandscapeModule.GroundRegionType || typeId == LandscapeModule.PathType || typeId == LandscapeModule.FenceType;
    }
}
