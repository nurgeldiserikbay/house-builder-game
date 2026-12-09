using System.Collections.Generic;

namespace HouseBuilder.Core.Projection
{
    /// <summary>
    /// WM-03 domain → Unity conversion, kept in pure C# so it is tested without the Editor: millimetres become metres,
    /// Z is reflected (x, y, -z) because Unity is left-handed, and every triangle's winding is reversed so it still faces
    /// outward (Unity front faces are clockwise). The Unity adapter only copies these arrays into a Mesh.
    /// </summary>
    public static class UnityBasis
    {
        public const double MetresPerMm = 0.001;

        public static float[] Positions(MeshBuffer mesh)
        {
            var result = new float[mesh.Positions.Count * 3];
            for (int i = 0; i < mesh.Positions.Count; i++)
            {
                var p = mesh.Positions[i];
                result[i * 3] = (float)(p.X * MetresPerMm);
                result[i * 3 + 1] = (float)(p.Y * MetresPerMm);
                result[i * 3 + 2] = (float)(-p.Z * MetresPerMm);
            }
            return result;
        }

        public static int[] Triangles(MeshBuffer mesh)
        {
            var src = mesh.Indices;
            var result = new int[src.Count];
            for (int i = 0; i < src.Count; i += 3)
            {
                result[i] = src[i];
                result[i + 1] = src[i + 2];
                result[i + 2] = src[i + 1];
            }
            return result;
        }

        /// <summary>Unity-side triangle index ranges per surface (same ranges as the domain buffer).</summary>
        public static IReadOnlyList<MeshSurface> Submeshes(MeshBuffer mesh) => mesh.Surfaces;
    }
}
