using System;
using System.Collections.Generic;

namespace HouseBuilder.Core.Contracts.Data
{
    public enum DataKind
    {
        Null,
        Bool,
        Integer,
        String,
        Array,
        Object,
    }

    /// <summary>
    /// Reflection-free JSON value tree (IL2CPP-safe). Objects keep every member, including unknown ones,
    /// so round-trips never drop data (MOD-08). Numbers are integers only: floats fail closed, large
    /// domain integers travel as decimal strings per schemas.
    /// </summary>
    public sealed class DataValue
    {
        private readonly List<KeyValuePair<string, DataValue>> _members;
        private readonly List<DataValue> _items;

        private DataValue(DataKind kind, bool b = false, long i = 0, string s = null,
            List<DataValue> items = null, List<KeyValuePair<string, DataValue>> members = null)
        {
            Kind = kind;
            Bool = b;
            Integer = i;
            String = s;
            _items = items;
            _members = members;
        }

        public DataKind Kind { get; }
        public bool Bool { get; }
        public long Integer { get; }
        public string String { get; }
        public IReadOnlyList<DataValue> Items => _items;
        public IReadOnlyList<KeyValuePair<string, DataValue>> Members => _members;

        public static readonly DataValue Null = new DataValue(DataKind.Null);
        public static DataValue Of(bool b) => new DataValue(DataKind.Bool, b: b);
        public static DataValue Of(long i) => new DataValue(DataKind.Integer, i: i);
        public static DataValue Of(string s) => new DataValue(DataKind.String, s: s ?? throw new ArgumentNullException(nameof(s)));
        public static DataValue Array(IEnumerable<DataValue> items) => new DataValue(DataKind.Array, items: new List<DataValue>(items));

        /// <summary>Object from members; duplicate keys are rejected.</summary>
        public static DataValue Object(IEnumerable<KeyValuePair<string, DataValue>> members)
        {
            var list = new List<KeyValuePair<string, DataValue>>(members);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in list)
                if (!seen.Add(m.Key)) throw new ArgumentException("duplicate key " + m.Key);
            return new DataValue(DataKind.Object, members: list);
        }

        public DataValue Get(string key)
        {
            if (Kind != DataKind.Object) return null;
            foreach (var m in _members)
                if (string.Equals(m.Key, key, StringComparison.Ordinal)) return m.Value;
            return null;
        }

        /// <summary>Copy with one member set (added at the end if new); other members, including unknown ones, kept.</summary>
        public DataValue With(string key, DataValue value)
        {
            if (Kind != DataKind.Object) throw new InvalidOperationException("not an object");
            var list = new List<KeyValuePair<string, DataValue>>(_members.Count + 1);
            bool replaced = false;
            foreach (var m in _members)
            {
                if (string.Equals(m.Key, key, StringComparison.Ordinal))
                {
                    list.Add(new KeyValuePair<string, DataValue>(key, value));
                    replaced = true;
                }
                else
                {
                    list.Add(m);
                }
            }
            if (!replaced) list.Add(new KeyValuePair<string, DataValue>(key, value));
            return new DataValue(DataKind.Object, members: list);
        }

        public DataValue Without(string key)
        {
            if (Kind != DataKind.Object) throw new InvalidOperationException("not an object");
            var list = _members.FindAll(m => !string.Equals(m.Key, key, StringComparison.Ordinal));
            return new DataValue(DataKind.Object, members: list);
        }

        public override string ToString() => CanonicalJson.Write(this);
    }
}
