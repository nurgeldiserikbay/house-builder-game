using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HouseBuilder.Core.Contracts.Modules
{
    /// <summary>MAJOR.MINOR.PATCH; prerelease/build metadata not supported in the prototype.</summary>
    public readonly struct ModuleVersion : IComparable<ModuleVersion>
    {
        public ModuleVersion(int major, int minor, int patch)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
        }

        public int Major { get; }
        public int Minor { get; }
        public int Patch { get; }

        public static bool TryParse(string s, out ModuleVersion v)
        {
            v = default;
            if (s == null) return false;
            var parts = s.Split('.');
            if (parts.Length != 3) return false;
            var n = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (parts[i].Length == 0 || parts[i].Length > 9 || (parts[i].Length > 1 && parts[i][0] == '0')) return false;
                foreach (char c in parts[i]) if (c < '0' || c > '9') return false;
                n[i] = int.Parse(parts[i], CultureInfo.InvariantCulture);
            }
            v = new ModuleVersion(n[0], n[1], n[2]);
            return true;
        }

        public int CompareTo(ModuleVersion o)
        {
            int c = Major.CompareTo(o.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(o.Minor);
            return c != 0 ? c : Patch.CompareTo(o.Patch);
        }

        public override string ToString() => Major + "." + Minor + "." + Patch;
    }

    /// <summary>
    /// Version range. Supported forms: "^1.2.3" (same major, &gt;=), "&gt;=1.0.0 &lt;2.0.0", exact "1.2.3",
    /// wildcards "1.x" (= ^1.0.0) and "1.2.x" (&gt;=1.2.0 &lt;1.3.0) as used by pack-manifest appApiRange.
    /// Anything else fails closed.
    /// </summary>
    public sealed class VersionRange
    {
        private readonly ModuleVersion _min;
        private readonly ModuleVersion? _maxExclusive;
        private readonly bool _exact;

        private VersionRange(ModuleVersion min, ModuleVersion? maxExclusive, bool exact)
        {
            _min = min;
            _maxExclusive = maxExclusive;
            _exact = exact;
        }

        public static bool TryParse(string s, out VersionRange range)
        {
            range = null;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.StartsWith("^", StringComparison.Ordinal))
            {
                if (!ModuleVersion.TryParse(s.Substring(1), out var v)) return false;
                range = new VersionRange(v, new ModuleVersion(v.Major + 1, 0, 0), false);
                return true;
            }
            var w = Regex.Match(s, @"^(0|[1-9][0-9]{0,8})\.(?:(0|[1-9][0-9]{0,8})\.)?x$");
            if (w.Success)
            {
                int major = int.Parse(w.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (!w.Groups[2].Success)
                {
                    range = new VersionRange(new ModuleVersion(major, 0, 0), new ModuleVersion(major + 1, 0, 0), false);
                    return true;
                }
                int minor = int.Parse(w.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                range = new VersionRange(new ModuleVersion(major, minor, 0), new ModuleVersion(major, minor + 1, 0), false);
                return true;
            }
            var m = Regex.Match(s, @"^>=\s*(\S+)\s+<\s*(\S+)$");
            if (m.Success)
            {
                if (!ModuleVersion.TryParse(m.Groups[1].Value, out var lo) || !ModuleVersion.TryParse(m.Groups[2].Value, out var hi)) return false;
                if (lo.CompareTo(hi) >= 0) return false;
                range = new VersionRange(lo, hi, false);
                return true;
            }
            if (ModuleVersion.TryParse(s, out var exact))
            {
                range = new VersionRange(exact, null, true);
                return true;
            }
            return false;
        }

        public bool Contains(ModuleVersion v)
        {
            if (_exact) return v.CompareTo(_min) == 0;
            return v.CompareTo(_min) >= 0 && (_maxExclusive == null || v.CompareTo(_maxExclusive.Value) < 0);
        }
    }

    /// <summary>module-manifest.v1 (MOD-02).</summary>
    public sealed class ModuleManifest
    {
        private static readonly Regex NamespacedId = new Regex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$");

        public ModuleManifest(string moduleId, string version, string coreApiRange,
            IReadOnlyDictionary<string, string> requiredModules = null,
            IReadOnlyDictionary<string, string> optionalModules = null,
            IReadOnlyList<string> componentTypes = null,
            IReadOnlyList<string> commandTypes = null)
        {
            ModuleId = moduleId;
            Version = version;
            CoreApiRange = coreApiRange;
            RequiredModules = requiredModules ?? new Dictionary<string, string>();
            OptionalModules = optionalModules ?? new Dictionary<string, string>();
            ComponentTypes = componentTypes ?? new string[0];
            CommandTypes = commandTypes ?? new string[0];
        }

        public string ModuleId { get; }
        public string Version { get; }
        public string CoreApiRange { get; }
        public IReadOnlyDictionary<string, string> RequiredModules { get; }
        public IReadOnlyDictionary<string, string> OptionalModules { get; }
        public IReadOnlyList<string> ComponentTypes { get; }
        public IReadOnlyList<string> CommandTypes { get; }

        public static bool IsNamespacedId(string id) => id != null && id.Length <= 128 && NamespacedId.IsMatch(id);
    }
}
