using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    /// <summary>
    /// Roof parameters v1 of the construction module (the schema leaves <c>parameters</c> open; names follow the docs
    /// fixture structures.v1.json): <c>roofType</c> "flat" | "gable", <c>overhangMm</c>, <c>thicknessMm</c>, and for gable
    /// <c>ridgeAxis</c> "X" | "Z" and <c>riseMm</c>. Millimetres are decimal strings like every other length.
    /// Geometry is checked by the S1 <see cref="RoofRules"/> (GEO-07, GEO-T12): gable needs an axis-aligned rectangle,
    /// overhang is 0 for now, and a slope that is not a whole number of mm is rejected rather than rounded.
    /// </summary>
    internal static class RoofShape
    {
        internal static string Check(DataValue footprint, DataValue parameters)
        {
            if (!Structure.TryPoints(footprint, out var ring) || parameters == null || parameters.Kind != DataKind.Object)
                return CommandError.ValidationFailed;
            var type = parameters.Get("roofType")?.String;
            if (!Structure.TryLong(parameters.Get("overhangMm"), out var overhang) || !Structure.Positive(parameters.Get("thicknessMm")))
                return GeometryError.InvalidRoofParameters;
            if (type == "flat")
            {
                if (parameters.Members.Count != 3) return GeometryError.InvalidRoofParameters;
                var r = RoofRules.FlatProjectedArea(ring, overhang);
                return r.IsOk ? null : r.Error;
            }
            if (type == "gable")
            {
                var axis = parameters.Get("ridgeAxis")?.String;
                if (parameters.Members.Count != 5 || (axis != "X" && axis != "Z") || !Structure.TryLong(parameters.Get("riseMm"), out var rise))
                    return GeometryError.InvalidRoofParameters;
                var r = RoofRules.Gable(ring, axis[0], rise, overhang);
                return r.IsOk ? null : r.Error;
            }
            return GeometryError.InvalidRoofParameters;
        }
    }

    /// <summary>game.construction.add_roof v1: a flat or gable roof of a building; support on walls is <see cref="RoofSupportRule"/>.</summary>
    public sealed class AddRoofPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.AddRoof;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("buildingId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("buildingId").String, out var buildingId) ||
                p.Get("definitionRef")?.Kind != DataKind.Object)
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var shape = RoofShape.Check(p.Get("footprint"), p.Get("parameters"));
            if (shape != null) return PlanResult.Fail(shape, "roof_shape");
            var scene = ConstructionModule.SceneOf(snapshot, buildingId, out var building);
            if (scene == null || building.Kind != EntityKinds.Building) return PlanResult.Fail(CommandError.ValidationFailed, "building_not_found", buildingId);

            var id = context.NewId("roof");
            var data = DataValue.Object(new[]
            {
                ConstructionModule.M("entityId", DataValue.Of(id.ToString())),
                ConstructionModule.M("kind", DataValue.Of(EntityKinds.Roof)),
                ConstructionModule.M("ownerId", DataValue.Of(buildingId.ToString())),
                ConstructionModule.M("footprint", p.Get("footprint")),
                ConstructionModule.M("parameters", p.Get("parameters")),
                ConstructionModule.M("definitionRef", p.Get("definitionRef")),
                ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
            });
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, null, data) });
        }
    }

    /// <summary>game.construction.update_roof v1: new footprint, parameters or definition; shape and support are re-checked.</summary>
    public sealed class UpdateRoofPlanner : ICommandPlanner
    {
        private static readonly string[] Fields = { "footprint", "parameters", "definitionRef" };

        public string TypeId => ConstructionModule.UpdateRoof;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            int present = 0;
            foreach (var f in Fields) if (p.Get(f) != null) present++;
            if (command.PayloadVersion != 1 || p.Get("roofId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("roofId").String, out var id) ||
                present == 0 || (p.Get("definitionRef") != null && p.Get("definitionRef").Kind != DataKind.Object))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, id, out var roof);
            if (scene == null || roof.Kind != EntityKinds.Roof) return PlanResult.Fail(CommandError.ValidationFailed, "roof_not_found", id);

            var after = roof.Data;
            foreach (var f in Fields)
                if (p.Get(f) != null) after = after.With(f, p.Get(f));
            var shape = RoofShape.Check(after.Get("footprint"), after.Get("parameters"));
            if (shape != null) return PlanResult.Fail(shape, "roof_shape");
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, roof.Data, after) });
        }
    }

    /// <summary>Exact 1-D coverage of a contour edge by collinear wall axes.</summary>
    internal static class WallCover
    {
        internal sealed class Wall
        {
            public EntityId Id;
            public Point2 Start, End;
            public long Top;
        }

        /// <summary>Walls of every level of <paramref name="buildingId"/> with their top elevation (level elevation + wall height).</summary>
        internal static List<Wall> OfBuilding(WorldIndex index, EntityId buildingId)
        {
            var result = new List<Wall>();
            foreach (var level in index.ChildrenOf(buildingId, EntityKinds.Level))
            {
                Structure.TryLong(level.Data.Get("elevationMm"), out var elevation);
                foreach (var seg in index.ChildrenOf(level.Id, EntityKinds.WallSegment))
                {
                    if (!index.TryGet(seg.Reference(ReferenceRoles.StartNode), out var s) || !index.TryGet(seg.Reference(ReferenceRoles.EndNode), out var e)) continue;
                    Structure.TryLong(seg.Data.Get("heightMm"), out var height);
                    result.Add(new Wall { Id = seg.Id, Start = new Point2(s.XMm, s.ZMm), End = new Point2(e.XMm, e.ZMm), Top = elevation + height });
                }
            }
            result.Sort((a, b) => a.Id.CompareTo(b.Id));
            return result;
        }

        /// <summary>
        /// True when the union of the axes of <paramref name="walls"/> that lie on the line of a-b and have top
        /// <paramref name="top"/> covers the whole closed edge a-b.
        /// </summary>
        internal static bool Covered(Point2 a, Point2 b, IEnumerable<Wall> walls, long top)
        {
            long dx = b.X - a.X, dz = b.Z - a.Z;
            long length = ExactMath.DotAlong(a, dx, dz, b);
            var spans = new List<(long from, long to)>();
            foreach (var w in walls)
            {
                if (w.Top != top || ExactMath.Orientation(a, b, w.Start) != 0 || ExactMath.Orientation(a, b, w.End) != 0) continue;
                long s = ExactMath.DotAlong(a, dx, dz, w.Start), e = ExactMath.DotAlong(a, dx, dz, w.End);
                spans.Add(s < e ? (s, e) : (e, s));
            }
            spans.Sort((x, y) => x.from.CompareTo(y.from));
            long reached = 0;
            foreach (var (from, to) in spans)
            {
                if (from > reached) break;
                if (to > reached) reached = to;
            }
            return reached >= length;
        }

        /// <summary>The single wall top that carries every edge of <paramref name="ring"/>, or null when there is none.</summary>
        internal static long? CommonTop(IReadOnlyList<Point2> ring, List<Wall> walls)
        {
            var tops = new SortedSet<long>();
            foreach (var w in walls) tops.Add(w.Top);
            foreach (var top in tops)
            {
                bool all = true;
                for (int i = 0; i < ring.Count && all; i++)
                    all = Covered(ring[i], ring[(i + 1) % ring.Count], walls, top);
                if (all) return top;
            }
            return null;
        }
    }

    /// <summary>
    /// STR-02 / STR-07 first-release profile for roofs (STR-T01, STR-T03, GEO-T12): every edge of the roof footprint
    /// stands on walls of the building, and all those walls end at one height. Removing, shortening or lowering a
    /// carrying wall is therefore rejected (MISSING_SUPPORT) unless the same batch keeps the edge covered.
    /// Also checks overhead and interlevel slabs the same way: their contour rests on walls whose top equals the slab
    /// bottom (elevation - thickness, elevation being the top surface as for foundations). Spans are not limited yet.
    /// </summary>
    public sealed class RoofSupportRule : IProjectRule
    {
        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            bool relevant = false;
            foreach (var c in changes.Changes)
                foreach (var side in new[] { c.Before, c.After })
                {
                    var kind = side?.Get("kind")?.String;
                    if (kind == EntityKinds.Roof || kind == EntityKinds.Slab || kind == EntityKinds.WallSegment ||
                        kind == EntityKinds.WallNode || kind == EntityKinds.Level) relevant = true;
                }
            var result = new List<Diagnostic>();
            if (!relevant) return result;

            foreach (var scene in proposed.AllScenes())
            {
                var index = new WorldIndex(scene);
                var carried = new List<WorldEntity>();
                foreach (var e in scene.Entities)
                    if (e.Kind == EntityKinds.Roof || (e.Kind == EntityKinds.Slab && e.Data.Get("role")?.String != "floor")) carried.Add(e);
                carried.Sort((a, b) => a.Id.CompareTo(b.Id));
                foreach (var e in carried)
                {
                    var d = e.Kind == EntityKinds.Roof ? CheckRoof(index, e) : CheckSlab(index, e);
                    if (d != null) result.Add(d);
                }
            }
            return result;
        }

        private static Diagnostic CheckRoof(WorldIndex index, WorldEntity roof)
        {
            if (!Structure.TryPoints(roof.Data.Get("footprint"), out var ring)) return new Diagnostic(GeometryError.UnsupportedRoofFootprint, new[] { roof.Id });
            var walls = WallCover.OfBuilding(index, roof.OwnerId);
            return WallCover.CommonTop(ring, walls) == null
                ? new Diagnostic(GeometryError.MissingSupport, new[] { roof.Id }, "roof_not_on_walls")
                : null;
        }

        private static Diagnostic CheckSlab(WorldIndex index, WorldEntity slab)
        {
            if (!Structure.TryPoints(slab.Data.Get("polygon"), out var ring) || !index.TryGet(slab.OwnerId, out var level))
                return new Diagnostic(GeometryError.InvalidPolygon, new[] { slab.Id });
            Structure.TryLong(slab.Data.Get("elevationMm"), out var top);
            Structure.TryLong(slab.Data.Get("thicknessMm"), out var thickness);
            var walls = WallCover.OfBuilding(index, level.OwnerId);
            for (int i = 0; i < ring.Count; i++)
                if (!WallCover.Covered(ring[i], ring[(i + 1) % ring.Count], walls, top - thickness))
                    return new Diagnostic(GeometryError.MissingSupport, new[] { slab.Id }, "slab_not_on_walls");
            return null;
        }
    }
}
