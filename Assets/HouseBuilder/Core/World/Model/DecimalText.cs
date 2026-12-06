namespace HouseBuilder.Core.World.Model
{
    /// <summary>
    /// Strict decimal-string codecs for 64-bit schema fields (DATA_CONTRACTS: int64/uint64 travel as
    /// decimal strings). Only the canonical form is accepted: no sign on zero, no leading zeros,
    /// no '+', no whitespace, in range. Non-canonical text fails closed instead of being normalised.
    /// </summary>
    public static class DecimalText
    {
        public static bool TryParseUInt64(string s, out ulong value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s) || s.Length > 20) return false;
            if (s.Length > 1 && s[0] == '0') return false;
            foreach (char c in s)
            {
                if (c < '0' || c > '9') return false;
                ulong d = (ulong)(c - '0');
                if (value > (ulong.MaxValue - d) / 10) return false;
                value = value * 10 + d;
            }
            return true;
        }

        public static bool TryParseInt64(string s, out long value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s)) return false;
            bool negative = s[0] == '-';
            string digits = negative ? s.Substring(1) : s;
            if (digits.Length == 0 || (negative && digits == "0")) return false;
            if (!TryParseUInt64(digits, out ulong magnitude)) return false;
            if (negative)
            {
                if (magnitude > 9223372036854775808UL) return false;
                value = magnitude == 9223372036854775808UL ? long.MinValue : -(long)magnitude;
                return true;
            }
            if (magnitude > long.MaxValue) return false;
            value = (long)magnitude;
            return true;
        }

        public static string Format(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public static string Format(ulong value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
