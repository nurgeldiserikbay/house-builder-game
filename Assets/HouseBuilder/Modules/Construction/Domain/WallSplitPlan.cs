using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    /// <summary>
    /// GEO-02 for build_wall (IMP-15, GEO-T03/T04/T05): normalizes the level's stored walls plus the new one and writes
    /// the result back as stored nodes and segments, so T and X junctions are real nodes of the saved graph.
    /// <list type="bullet">
    /// <item>A split wall keeps its ID on the part that contains its start; the other parts get IDs derived from the
    /// command ("split/{wallId}/{k}"), copy its parameters and keep its direction.</item>
    /// <item>The new wall's parts get "segment", "segment/1", ... in order from its start. New nodes are "node/start",
    /// "node/end" or "node/{x},{z}"; a node that already sits at a point is reused.</item>
    /// <item>Openings on a split wall move to the part that holds them, with the offset re-based (GEO-T09); a junction
    /// strictly inside an opening is OPENING_CONFLICT; a non-integral distance along a diagonal host is
    /// NON_INTEGRAL_DERIVED_LENGTH. Any other entity that depends on a split wall blocks the split
    /// (DEPENDENCY_UNRESOLVED) until attachments/finishes have their own remap (IMP-20/22).</item>
    /// <item>Fractional crossings, collinear overlaps and too-short parts fail with the GEO-02 error, nothing changes.</item>
    /// </list>
    /// </summary>
    internal static class WallSplitPlan
    {
        internal sealed class Stored
        {
            public WorldEntity Wall;
            public Point2 Start, End;
        }

        public static PlanResult Plan(Scene scene, EntityId levelId, Point2 start, Point2 end, DataValue payload, PlanningContext context)
        {
            var index = new WorldIndex(scene);
            var walls = new List<Stored>();
            foreach (var seg in index.ChildrenOf(levelId, EntityKinds.WallSegment))
            {
                if (!index.TryGet(seg.Reference(ReferenceRoles.StartNode), out var a) || !index.TryGet(seg.Reference(ReferenceRoles.EndNode), out var b))
                    return PlanResult.Fail(GeometryError.InvalidSegmentReference, null, seg.Id);
                walls.Add(new Stored { Wall = seg, Start = new Point2(a.XMm, a.ZMm), End = new Point2(b.XMm, b.ZMm) });
            }
            walls.Sort((x, y) => x.Wall.Id.CompareTo(y.Wall.Id));

            var inputs = new List<SegmentInput>(walls.Count + 1);
            foreach (var w in walls) inputs.Add(new SegmentInput(w.Start, w.End));
            inputs.Add(new SegmentInput(start, end));
            var graph = WallGraph.Normalize(inputs, GeometryProfile.Default);
            if (!graph.IsOk) return PlanResult.Fail(graph.Error);

            var pieces = new List<(Point2 from, Point2 to)>[inputs.Count];
            for (int i = 0; i < inputs.Count; i++) pieces[i] = new List<(Point2, Point2)>();
            foreach (var e in graph.Value.Edges)
            {
                var src = inputs[e.Source];
                Point2 p = graph.Value.Nodes[e.A], q = graph.Value.Nodes[e.B];
                long dx = src.End.X - src.Start.X, dz = src.End.Z - src.Start.Z;
                bool forward = ExactMath.DotAlong(src.Start, dx, dz, p) < ExactMath.DotAlong(src.Start, dx, dz, q);
                pieces[e.Source].Add(forward ? (p, q) : (q, p));
            }
            int self = walls.Count;
            if (pieces[self].Count == 0) return PlanResult.Ok(new RecordChange[0]); // exact duplicate: no-op

            var changes = new List<RecordChange>();
            var nodes = new Dictionary<Point2, EntityId>();
            foreach (var n in index.ChildrenOf(levelId, EntityKinds.WallNode))
            {
                var at = new Point2(n.XMm, n.ZMm);
                if (!nodes.TryGetValue(at, out var known) || n.Id.CompareTo(known) < 0) nodes[at] = n.Id;
            }
            EntityId Node(Point2 at)
            {
                if (nodes.TryGetValue(at, out var id)) return id;
                id = context.NewId(at == start ? "node/start" : at == end ? "node/end" : "node/" + at.X + "," + at.Z);
                nodes[at] = id;
                changes.Add(ConstructionModule.Change(scene, id, null, NodeData(id, levelId, at)));
                return id;
            }

            for (int i = 0; i < walls.Count; i++)
            {
                if (pieces[i].Count < 2) continue;
                var failure = SplitStored(scene, index, walls[i], Sorted(pieces[i], walls[i].Start, walls[i].End), Node, context, changes);
                if (failure != null) return PlanResult.Fail(failure);
            }

            var own = Sorted(pieces[self], start, end);
            for (int k = 0; k < own.Count; k++)
            {
                var id = context.NewId(k == 0 ? "segment" : "segment/" + k);
                var data = DataValue.Object(new[]
                {
                    ConstructionModule.M("entityId", DataValue.Of(id.ToString())),
                    ConstructionModule.M("kind", DataValue.Of(EntityKinds.WallSegment)),
                    ConstructionModule.M("ownerId", DataValue.Of(levelId.ToString())),
                    ConstructionModule.M("startNodeId", DataValue.Of(Node(own[k].from).ToString())),
                    ConstructionModule.M("endNodeId", DataValue.Of(Node(own[k].to).ToString())),
                    ConstructionModule.M("thicknessMm", payload.Get("thicknessMm")),
                    ConstructionModule.M("heightMm", payload.Get("heightMm")),
                    ConstructionModule.M("definitionRef", payload.Get("definitionRef")),
                    ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
                });
                changes.Add(ConstructionModule.Change(scene, id, null, data));
            }
            return PlanResult.Ok(changes);
        }

        private static List<(Point2 from, Point2 to)> Sorted(List<(Point2 from, Point2 to)> list, Point2 a, Point2 b)
        {
            long dx = b.X - a.X, dz = b.Z - a.Z;
            list.Sort((p, q) => ExactMath.DotAlong(a, dx, dz, p.from).CompareTo(ExactMath.DotAlong(a, dx, dz, q.from)));
            return list;
        }

        internal static Diagnostic SplitStored(Scene scene, WorldIndex index, Stored host, List<(Point2 from, Point2 to)> parts,
            System.Func<Point2, EntityId> node, PlanningContext context, List<RecordChange> changes)
        {
            var openings = new List<WorldEntity>();
            var blockers = new List<EntityId>();
            foreach (var e in scene.Entities)
            {
                if (e.Id == host.Wall.Id) continue;
                if (e.Kind == EntityKinds.Opening && e.OwnerId == host.Wall.Id) { openings.Add(e); continue; }
                if (e.OwnerId == host.Wall.Id) { blockers.Add(e.Id); continue; }
                foreach (var r in e.References)
                    if (r.Target == host.Wall.Id) { blockers.Add(e.Id); break; }
            }
            if (blockers.Count > 0)
            {
                blockers.Sort();
                return new Diagnostic(CommandError.DependencyUnresolved, blockers, "split_wall_has_dependents");
            }

            // Distance of every part start from the host start, in whole mm (needed only to re-base openings).
            var at = new long[parts.Count + 1];
            if (openings.Count > 0)
            {
                for (int k = 1; k <= parts.Count; k++)
                {
                    var p = k < parts.Count ? parts[k].from : host.End;
                    if (!ExactMath.TryExactSqrt(ExactMath.LengthSquared(host.Start, p), out at[k]))
                        return new Diagnostic(GeometryError.NonIntegralDerivedLength, new[] { host.Wall.Id });
                }
            }

            var ids = new EntityId[parts.Count];
            for (int k = 0; k < parts.Count; k++)
            {
                ids[k] = k == 0 ? host.Wall.Id : context.NewId("split/" + host.Wall.Id + "/" + k);
                var data = host.Wall.Data
                    .With("entityId", DataValue.Of(ids[k].ToString()))
                    .With("startNodeId", DataValue.Of(node(parts[k].from).ToString()))
                    .With("endNodeId", DataValue.Of(node(parts[k].to).ToString()));
                changes.Add(ConstructionModule.Change(scene, ids[k], k == 0 ? host.Wall.Data : null, data));
            }

            openings.Sort((x, y) => x.Id.CompareTo(y.Id));
            foreach (var o in openings)
            {
                if (!DecimalText.TryParseInt64(o.Data.Get("offsetMm")?.String, out var offset) ||
                    !DecimalText.TryParseInt64(o.Data.Get("widthMm")?.String, out var width))
                    return new Diagnostic(GeometryError.OpeningConflict, new[] { o.Id }, "opening_unreadable");
                int part = -1;
                for (int k = 0; k < parts.Count; k++)
                    if (at[k] <= offset && offset + width <= at[k + 1]) { part = k; break; }
                if (part < 0) return new Diagnostic(GeometryError.OpeningConflict, new[] { o.Id, host.Wall.Id }, "junction_inside_opening");
                if (part == 0) continue;
                var moved = o.Data.With("ownerId", DataValue.Of(ids[part].ToString()))
                    .With("offsetMm", DataValue.Of(DecimalText.Format(offset - at[part])));
                changes.Add(ConstructionModule.Change(scene, o.Id, o.Data, moved));
            }
            return null;
        }

        internal static DataValue NodeData(EntityId id, EntityId levelId, Point2 p) => DataValue.Object(new[]
        {
            ConstructionModule.M("entityId", DataValue.Of(id.ToString())),
            ConstructionModule.M("kind", DataValue.Of(EntityKinds.WallNode)),
            ConstructionModule.M("ownerId", DataValue.Of(levelId.ToString())),
            ConstructionModule.M("xMm", DataValue.Of(DecimalText.Format(p.X))),
            ConstructionModule.M("zMm", DataValue.Of(DecimalText.Format(p.Z))),
            ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
        });
    }
}
