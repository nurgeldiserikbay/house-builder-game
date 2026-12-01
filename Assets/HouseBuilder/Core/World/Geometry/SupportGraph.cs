using System.Collections.Generic;

namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>STR support reachability: no cycles, every element reaches a root. Contact area/span are separate rules.</summary>
    public static class SupportGraph
    {
        public static string Validate(IReadOnlyCollection<string> nodes, IReadOnlyCollection<string> roots, IReadOnlyList<(string child, string parent)> edges)
        {
            var parents = new Dictionary<string, List<string>>();
            foreach (var n in nodes) parents[n] = new List<string>();
            foreach (var (child, parent) in edges)
            {
                if (!parents.ContainsKey(child) || !parents.ContainsKey(parent)) return GeometryError.MissingSupport;
                parents[child].Add(parent);
            }

            // Iterative 3-colour DFS (no recursion: hostile inputs must not overflow the stack).
            var state = new Dictionary<string, int>();
            foreach (var start in nodes)
            {
                if (state.ContainsKey(start)) continue;
                var stack = new Stack<(string node, int next)>();
                stack.Push((start, 0));
                state[start] = 1;
                while (stack.Count > 0)
                {
                    var (node, next) = stack.Pop();
                    var ps = parents[node];
                    if (next < ps.Count)
                    {
                        stack.Push((node, next + 1));
                        string p = ps[next];
                        state.TryGetValue(p, out int s);
                        if (s == 1) return GeometryError.SupportCycle;
                        if (s == 0)
                        {
                            state[p] = 1;
                            stack.Push((p, 0));
                        }
                    }
                    else
                    {
                        state[node] = 2;
                    }
                }
            }

            var rootSet = new HashSet<string>(roots);
            var rooted = new HashSet<string>();
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var n in nodes)
                {
                    if (rooted.Contains(n)) continue;
                    if (rootSet.Contains(n) || parents[n].Exists(rooted.Contains))
                    {
                        rooted.Add(n);
                        changed = true;
                    }
                }
            }
            return rooted.Count == nodes.Count ? null : GeometryError.MissingSupport;
        }
    }
}
