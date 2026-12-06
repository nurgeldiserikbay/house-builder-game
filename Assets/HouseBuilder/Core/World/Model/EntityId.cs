using System;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>
    /// Stable entity/scope identifier (WM-01, WM-09): a canonical lowercase RFC 4122 UUID string,
    /// exactly as the schemas require. Comparison is ordinal on the canonical text, so ordering is
    /// identical on every platform and in every language.
    /// </summary>
    public readonly struct EntityId : IEquatable<EntityId>, IComparable<EntityId>
    {
        private readonly string _text;

        private EntityId(string text) { _text = text; }

        public bool IsEmpty => _text == null;

        public override string ToString() => _text ?? "";

        public static bool TryParse(string text, out EntityId id)
        {
            id = default;
            if (text == null || text.Length != 36) return false;
            for (int i = 0; i < 36; i++)
            {
                char c = text[i];
                bool dash = i == 8 || i == 13 || i == 18 || i == 23;
                if (dash ? c != '-' : !IsLowerHex(c)) return false;
            }
            id = new EntityId(text);
            return true;
        }

        public static EntityId Parse(string text)
        {
            if (!TryParse(text, out var id)) throw new FormatException("INVALID_ENTITY_ID");
            return id;
        }

        /// <summary>16 bytes in RFC 4122 network order (the order the text is written in).</summary>
        public byte[] ToBytes()
        {
            if (_text == null) throw new InvalidOperationException("empty id");
            var bytes = new byte[16];
            int b = 0;
            for (int i = 0; i < 36; i++)
            {
                if (_text[i] == '-') continue;
                bytes[b / 2] = (byte)(bytes[b / 2] | (Hex(_text[i]) << (b % 2 == 0 ? 4 : 0)));
                b++;
            }
            return bytes;
        }

        public static EntityId FromBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length != 16) throw new ArgumentException("16 bytes expected");
            const string digits = "0123456789abcdef";
            var chars = new char[36];
            int c = 0;
            for (int i = 0; i < 16; i++)
            {
                if (i == 4 || i == 6 || i == 8 || i == 10) chars[c++] = '-';
                chars[c++] = digits[bytes[i] >> 4];
                chars[c++] = digits[bytes[i] & 0xF];
            }
            return new EntityId(new string(chars));
        }

        public bool Equals(EntityId other) => string.Equals(_text, other._text, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is EntityId other && Equals(other);
        public override int GetHashCode() => _text == null ? 0 : StringComparer.Ordinal.GetHashCode(_text);
        public int CompareTo(EntityId other) => string.CompareOrdinal(_text, other._text);
        public static bool operator ==(EntityId a, EntityId b) => a.Equals(b);
        public static bool operator !=(EntityId a, EntityId b) => !a.Equals(b);

        private static bool IsLowerHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
        private static int Hex(char c) => c <= '9' ? c - '0' : c - 'a' + 10;
    }
}
