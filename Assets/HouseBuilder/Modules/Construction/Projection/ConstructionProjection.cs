using System;
using System.Collections.Generic;
using HouseBuilder.Core.Projection;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;

namespace HouseBuilder.Modules.Construction.Projection
{
    /// <summary>
    /// IMP-18: derived meshes of construction entities, rebuilt from the committed world and never saved (GEO-08).
    /// Coordinates are building-local millimetres (the Unity adapter places the building by its localOrigin and
    /// converts with <see cref="UnityBasis"/>). Returns null for kinds without a mesh (nodes, openings, levels) and for
    /// data that the rules would have rejected; a valid committed world always yields a mesh.
    /// </summary>
    public static class ConstructionProjection
    {
        public static MeshBuffer Build(WorldIndex index, WorldEntity entity)
        {
            switch (entity.Kind)
            {
                case EntityKinds.WallSegment: return Wall(index, entity);
                case EntityKinds.Foundation:
                case EntityKinds.Slab: return Plate(entity);
                case EntityKinds.Roof: return Roof(index, entity);
                default: return null;
            }
        }

        private static MeshBuffer Plate(WorldEntity e)
        {
            if (!Structure.TryPoints(e.Data.Get("polygon"), out var ring) || !Structure.TryLong(e.Data.Get("elevationMm"), out var top) ||
                !Structure.TryLong(e.Data.Get("thicknessMm"), out var thickness)) return null;
            var holes = new List<IReadOnlyList<Point2>>();
            if (e.Data.Get("holes") != null)
            {
                if (!SlabShape.TryHoles(e.Data.Get("holes"), out var h)) return null;
                holes = h;
            }
            return Shapes.Plate(ring, holes, top - thickness, top);
        }

        private static MeshBuffer Roof(WorldIndex index, WorldEntity roof)
        {
            var p = roof.Data.Get("parameters");
            if (!Structure.TryPoints(roof.Data.Get("footprint"), out var ring) || p == null) return null;
            var eave = WallCover.CommonTop(ring, WallCover.OfBuilding(index, roof.OwnerId));
            if (eave == null) return null;
            if (p.Get("roofType")?.String == "flat" && Structure.TryLong(p.Get("thicknessMm"), out var thickness))
                return Shapes.Plate(ring, new IReadOnlyList<Point2>[0], eave.Value, eave.Value + thickness);
            if (p.Get("roofType")?.String == "gable" && Structure.TryLong(p.Get("riseMm"), out var rise) && p.Get("ridgeAxis")?.String is string axis && axis.Length == 1)
                return Shapes.Gable(ring, axis[0], rise, eave.Value);
            return null;
        }

        private static MeshBuffer Wall(WorldIndex index, WorldEntity wall)
        {
            if (!index.TryGet(wall.OwnerId, out var level) || !Ends(index, wall, out var s, out var e) ||
                !Structure.TryLong(wall.Data.Get("thicknessMm"), out var thickness) || !Structure.TryLong(wall.Data.Get("heightMm"), out var height))
                return null;
            Structure.TryLong(level.Data.Get("elevationMm"), out var elevation);
            var holes = new List<WallHole>();
            var openings = new List<WorldEntity>(index.ChildrenOf(wall.Id, EntityKinds.Opening));
            openings.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (var o in openings)
            {
                if (!Structure.TryLong(o.Data.Get("offsetMm"), out var off) || !Structure.TryLong(o.Data.Get("widthMm"), out var w) ||
                    !Structure.TryLong(o.Data.Get("sillMm"), out var sill) || !Structure.TryLong(o.Data.Get("heightMm"), out var h)) return null;
                holes.Add(new WallHole("opening/" + o.Id, new OpeningSpec(off, w, sill, h)));
            }
            var siblings = new List<WorldEntity>(index.ChildrenOf(level.Id, EntityKinds.WallSegment));
            return Shapes.Wall(s, e, thickness, elevation, height, holes,
                Extension(index, wall, siblings, wall.Reference(ReferenceRoles.StartNode), s, e),
                Extension(index, wall, siblings, wall.Reference(ReferenceRoles.EndNode), e, s));
        }

        private static bool Ends(WorldIndex index, WorldEntity wall, out Point2 start, out Point2 end)
        {
            start = end = default;
            if (!index.TryGet(wall.Reference(ReferenceRoles.StartNode), out var a) || !index.TryGet(wall.Reference(ReferenceRoles.EndNode), out var b)) return false;
            start = new Point2(a.XMm, a.ZMm);
            end = new Point2(b.XMm, b.ZMm);
            return true;
        }

        /// <summary>
        /// Junction fill, v1 (GEO-04 miters are still open): at a node where this wall has no straight continuation,
        /// the wall with the smallest ID among such walls is lengthened by half the thickest other wall there, which
        /// closes the outer corner of an L and runs a T stem into the through wall. Collinear continuations and free
        /// ends are not lengthened.
        /// </summary>
        internal static double Extension(WorldIndex index, WorldEntity wall, List<WorldEntity> siblings, EntityId node, Point2 at, Point2 far)
        {
            var atNode = new List<(WorldEntity w, Point2 other)>();
            foreach (var w in siblings)
            {
                if (!Ends(index, w, out var a, out var b)) continue;
                if (w.Reference(ReferenceRoles.StartNode) == node) atNode.Add((w, b));
                else if (w.Reference(ReferenceRoles.EndNode) == node) atNode.Add((w, a));
            }
            if (atNode.Count < 2) return 0;
            bool Continued((WorldEntity w, Point2 other) x)
            {
                foreach (var y in atNode)
                    if (y.w.Id != x.w.Id && ExactMath.Orientation(at, x.other, y.other) == 0 &&
                        ExactMath.DotAlong(at, x.other.X - at.X, x.other.Z - at.Z, y.other) < 0) return true;
                return false;
            }
            EntityId? first = null;
            long thickest = 0;
            foreach (var x in atNode)
            {
                if (x.w.Id != wall.Id && Structure.TryLong(x.w.Data.Get("thicknessMm"), out var t)) thickest = Math.Max(thickest, t);
                if (!Continued(x) && (first == null || x.w.Id.CompareTo(first.Value) < 0)) first = x.w.Id;
            }
            return first == wall.Id ? thickest / 2.0 : 0;
        }
    }
}
