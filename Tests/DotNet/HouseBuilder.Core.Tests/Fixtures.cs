using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HouseBuilder.Core.World.Geometry;

namespace HouseBuilder.Core.Tests
{
    /// <summary>Loads docs fixtures mirrored at the pinned docs SHA (docs-pin.json).</summary>
    internal static class Fixtures
    {
        private static string Root()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docs-pin.json"))) dir = dir.Parent;
            if (dir == null) throw new InvalidOperationException("docs-pin.json not found above test output");
            return dir.FullName;
        }

        /// <summary>Text of a file under the repository root, e.g. Text("Fixtures", "docs", "schema", "x.json").</summary>
        public static string Text(params string[] parts)
        {
            var all = new string[parts.Length + 1];
            all[0] = Root();
            Array.Copy(parts, 0, all, 1, parts.Length);
            return File.ReadAllText(Path.Combine(all));
        }

        public static JsonElement Case(string file, string id)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "Fixtures", "docs", "geometry", file)));
            var found = doc.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);
            return found.Clone();
        }

        public static IEnumerable<object[]> Ids(string file)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "Fixtures", "docs", "geometry", file)));
            return doc.RootElement.GetProperty("cases").EnumerateArray()
                .Select(c => new object[] { c.GetProperty("id").GetString() }).ToList();
        }

        public static Point2 P(JsonElement e) => new Point2(e[0].GetInt64(), e[1].GetInt64());

        public static List<Point2> Ring(JsonElement e) => e.EnumerateArray().Select(P).ToList();

        public static List<SegmentInput> Segments(JsonElement c)
        {
            var v = c.GetProperty("vertices").EnumerateArray().Select(P).ToList();
            return c.GetProperty("segments").EnumerateArray()
                .Select(s => new SegmentInput(v[s[0].GetInt32()], v[s[1].GetInt32()])).ToList();
        }

        public static long Long(JsonElement e) => e.ValueKind == JsonValueKind.String ? long.Parse(e.GetString()) : e.GetInt64();
    }
}
