using System.Collections.Generic;
using HouseBuilder.Core.World.Geometry;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>Rooms of one level, derived from its stored wall nodes and segments.</summary>
    public sealed class LevelRooms
    {
        public LevelRooms(NormalizedGraph graph, IReadOnlyList<DetectedRoom> rooms, IReadOnlyList<EntityId> sourceSegments)
        {
            Graph = graph;
            Rooms = rooms;
            SourceSegments = sourceSegments;
        }

        public NormalizedGraph Graph { get; }
        public IReadOnlyList<DetectedRoom> Rooms { get; }

        /// <summary>Segment entity per <see cref="GraphEdge.Source"/> index of the normalized graph.</summary>
        public IReadOnlyList<EntityId> SourceSegments { get; }
    }

    /// <summary>
    /// Bridge from the saved world to S1 geometry: rooms are derived data (WM-05), recomputed from the
    /// authoritative wall graph of a level, never stored. Segments are fed in ID order so the result does not
    /// depend on stored entity order. Requires a snapshot that passed <see cref="WorldInvariants"/>.
    /// </summary>
    public static class LevelTopology
    {
        public static GeometryResult<LevelRooms> Build(WorldIndex index, EntityId levelId, GeometryProfile profile)
        {
            var inputs = new List<SegmentInput>();
            var sources = new List<EntityId>();
            foreach (var seg in index.ChildrenOf(levelId, EntityKinds.WallSegment))
            {
                if (!index.TryGet(seg.Reference(ReferenceRoles.StartNode), out var a) ||
                    !index.TryGet(seg.Reference(ReferenceRoles.EndNode), out var b))
                    return GeometryResult<LevelRooms>.Fail(GeometryError.InvalidSegmentReference);
                inputs.Add(new SegmentInput(new Point2(a.XMm, a.ZMm), new Point2(b.XMm, b.ZMm)));
                sources.Add(seg.Id);
            }
            var graph = WallGraph.Normalize(inputs, profile);
            if (!graph.IsOk) return GeometryResult<LevelRooms>.Fail(graph.Error);
            return GeometryResult<LevelRooms>.Ok(new LevelRooms(graph.Value, RoomDetector.Detect(graph.Value), sources));
        }
    }
}
