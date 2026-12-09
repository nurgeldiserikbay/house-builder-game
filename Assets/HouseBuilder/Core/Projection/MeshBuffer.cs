using System;
using System.Collections.Generic;

namespace HouseBuilder.Core.Projection
{
    /// <summary>A 3-D point of derived geometry in domain millimetres (X east, Y up, Z south; right-handed, WM-03).</summary>
    public readonly struct Vec3 : IEquatable<Vec3>
    {
        public readonly double X, Y, Z;

        public Vec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator *(Vec3 a, double k) => new Vec3(a.X * k, a.Y * k, a.Z * k);
        public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public double Length => Math.Sqrt(Dot(this, this));
        public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is Vec3 v && Equals(v);
        public override int GetHashCode() => (X, Y, Z).GetHashCode();
        public override string ToString() => "(" + X + ", " + Y + ", " + Z + ")";
    }

    /// <summary>One semantic surface of a mesh: a stable key (WM-04) and the index range of its triangles.</summary>
    public sealed class MeshSurface
    {
        public MeshSurface(string key, int firstIndex, int indexCount)
        {
            Key = key;
            FirstIndex = firstIndex;
            IndexCount = indexCount;
        }

        public string Key { get; }
        public int FirstIndex { get; }
        public int IndexCount { get; }
    }

    /// <summary>
    /// Derived, never saved mesh data of one entity (GEO-08): positions in domain mm, triangles wound counter-clockwise
    /// when seen from the outside in the right-handed domain frame, grouped into surfaces with stable keys. Rebuilding
    /// from the same world gives byte-identical buffers. Unity conversion is <see cref="UnityBasis"/>.
    /// </summary>
    public sealed class MeshBuffer
    {
        private readonly List<Vec3> _positions = new List<Vec3>();
        private readonly List<int> _indices = new List<int>();
        private readonly List<MeshSurface> _surfaces = new List<MeshSurface>();
        private string _openKey;
        private int _openStart;

        public IReadOnlyList<Vec3> Positions => _positions;
        public IReadOnlyList<int> Indices => _indices;
        public IReadOnlyList<MeshSurface> Surfaces => _surfaces;

        /// <summary>Starts (or continues, when the key repeats) a surface; triangles added next belong to it.</summary>
        public void Surface(string key)
        {
            if (key == _openKey) return;
            Close();
            _openKey = key;
            _openStart = _indices.Count;
        }

        /// <summary>Adds a triangle and winds it so that it faces <paramref name="outward"/>; degenerate triangles are dropped.</summary>
        public void Triangle(Vec3 a, Vec3 b, Vec3 c, Vec3 outward)
        {
            if (_openKey == null) throw new InvalidOperationException("Surface(key) must be called first.");
            var n = Vec3.Cross(b - a, c - a);
            double d = Vec3.Dot(n, outward);
            if (d == 0) return;
            int i = _positions.Count;
            _positions.Add(a);
            if (d > 0)
            {
                _positions.Add(b);
                _positions.Add(c);
            }
            else
            {
                _positions.Add(c);
                _positions.Add(b);
            }
            _indices.Add(i);
            _indices.Add(i + 1);
            _indices.Add(i + 2);
        }

        /// <summary>Planar quad a-b-c-d (in order around its edge) as two triangles facing <paramref name="outward"/>.</summary>
        public void Quad(Vec3 a, Vec3 b, Vec3 c, Vec3 d, Vec3 outward)
        {
            Triangle(a, b, c, outward);
            Triangle(a, c, d, outward);
        }

        /// <summary>Ends the open surface; call once after the last triangle.</summary>
        public MeshBuffer Close()
        {
            if (_openKey != null && _indices.Count > _openStart)
                _surfaces.Add(new MeshSurface(_openKey, _openStart, _indices.Count - _openStart));
            _openKey = null;
            return this;
        }

        /// <summary>Area of one surface in mm² (sum of its triangles).</summary>
        public double Area(string key)
        {
            double total = 0;
            foreach (var s in _surfaces)
                if (s.Key == key)
                    for (int i = s.FirstIndex; i < s.FirstIndex + s.IndexCount; i += 3)
                        total += Vec3.Cross(_positions[_indices[i + 1]] - _positions[_indices[i]], _positions[_indices[i + 2]] - _positions[_indices[i]]).Length / 2;
            return total;
        }
    }
}
