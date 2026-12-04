using System.Collections.Generic;
using HouseBuilder.Core.World.Geometry;

namespace HouseBuilder.Presentation.Unity.Mesh
{
    /// <summary>
    /// IMP-04 (S4) test worlds as domain wall segments in integer millimetres. Segments are drawn piecewise (as a player
    /// would), with 45° corner cuts on integer lattice points; WallGraph.Normalize merges/splits them.
    /// </summary>
    public static class HbTestScenes
    {
        public const string Base = "base";
        public const string Stress = "stress";

        public static List<SegmentInput> Build(string scene) => scene == Stress ? StressScene() : BaseScene();

        /// <summary>12 × 10 m, 4 × 4 rooms, one 45° corner cut per room, one free-standing 1 × 1 m island (a hole). 100 segments.</summary>
        public static List<SegmentInput> BaseScene()
        {
            var s = new List<SegmentInput>();
            Grid(s, width: 12000, depth: 10000, cellX: 3000, cellZ: 2500, pieceX: 1500, pieceZ: 1250);
            CornerCuts(s, cellsX: 4, cellsZ: 4, cellX: 3000, cellZ: 2500, cut: 750, every: 1);
            // Island inside room (cell 1,1): becomes a hole of that room and a room of its own.
            Square(s, 3000 + 1000, 2500 + 750, 1000);
            return s;
        }

        /// <summary>60 × 40 m, 20 × 16 rooms, walls drawn in 1 m pieces, corner cuts in half the rooms. ~2020 segments.</summary>
        public static List<SegmentInput> StressScene()
        {
            var s = new List<SegmentInput>();
            Grid(s, width: 60000, depth: 40000, cellX: 3000, cellZ: 2500, pieceX: 1000, pieceZ: 1000);
            CornerCuts(s, cellsX: 20, cellsZ: 16, cellX: 3000, cellZ: 2500, cut: 500, every: 2);
            return s;
        }

        private static void Grid(List<SegmentInput> s, long width, long depth, long cellX, long cellZ, long pieceX, long pieceZ)
        {
            for (long x = 0; x <= width; x += cellX)
                for (long z = 0; z < depth; z += pieceZ)
                    s.Add(Seg(x, z, x, System.Math.Min(depth, z + pieceZ)));
            for (long z = 0; z <= depth; z += cellZ)
                for (long x = 0; x < width; x += pieceX)
                    s.Add(Seg(x, z, System.Math.Min(width, x + pieceX), z));
        }

        private static void CornerCuts(List<SegmentInput> s, int cellsX, int cellsZ, long cellX, long cellZ, long cut, int every)
        {
            for (int i = 0; i < cellsX; i++)
            {
                for (int j = 0; j < cellsZ; j++)
                {
                    if ((i + j) % every != 0) continue;
                    long x0 = i * cellX, z0 = j * cellZ, x1 = x0 + cellX, z1 = z0 + cellZ;
                    switch ((i * 3 + j) % 4)
                    {
                        case 0: s.Add(Seg(x0 + cut, z0, x0, z0 + cut)); break;
                        case 1: s.Add(Seg(x1 - cut, z0, x1, z0 + cut)); break;
                        case 2: s.Add(Seg(x1, z1 - cut, x1 - cut, z1)); break;
                        default: s.Add(Seg(x0, z1 - cut, x0 + cut, z1)); break;
                    }
                }
            }
        }

        private static void Square(List<SegmentInput> s, long x, long z, long size)
        {
            s.Add(Seg(x, z, x + size, z));
            s.Add(Seg(x + size, z, x + size, z + size));
            s.Add(Seg(x + size, z + size, x, z + size));
            s.Add(Seg(x, z + size, x, z));
        }

        private static SegmentInput Seg(long ax, long az, long bx, long bz) => new SegmentInput(new Point2(ax, az), new Point2(bx, bz));
    }
}
