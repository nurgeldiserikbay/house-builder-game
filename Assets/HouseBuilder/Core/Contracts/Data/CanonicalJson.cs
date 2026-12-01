using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HouseBuilder.Core.Contracts.Data
{
    public sealed class JsonLimits
    {
        public int MaxDepth { get; set; } = 64;
        public int MaxLength { get; set; } = 16 * 1024 * 1024;
        public int MaxStringLength { get; set; } = 1024 * 1024;
        public int MaxMembers { get; set; } = 100_000;
        public static JsonLimits Default => new JsonLimits();
    }

    /// <summary>
    /// Strict parser + canonical writer (OD-05 candidate profile "hb-canonical-1"):
    /// UTF-8, object keys sorted by ordinal UTF-16 code units, no insignificant whitespace, integers only
    /// (no fraction/exponent/-0/leading zeros), strings escape only '"', '\\' and control characters
    /// (\b \f \n \r \t short forms, other controls as \u00xx lowercase). Digest = SHA-256 of canonical UTF-8.
    /// Parser fails closed on duplicate keys, floats, depth/size limits, lone surrogates and trailing data.
    /// </summary>
    public static class CanonicalJson
    {
        public const string ProfileId = "hb-canonical-1";

        public static string Write(DataValue value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value);
            return sb.ToString();
        }

        public static string Sha256Hex(DataValue value)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(Write(value));
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(64);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static void WriteValue(StringBuilder sb, DataValue v)
        {
            switch (v.Kind)
            {
                case DataKind.Null: sb.Append("null"); break;
                case DataKind.Bool: sb.Append(v.Bool ? "true" : "false"); break;
                case DataKind.Integer: sb.Append(v.Integer.ToString(CultureInfo.InvariantCulture)); break;
                case DataKind.String: WriteString(sb, v.String); break;
                case DataKind.Array:
                    sb.Append('[');
                    for (int i = 0; i < v.Items.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteValue(sb, v.Items[i]);
                    }
                    sb.Append(']');
                    break;
                case DataKind.Object:
                    var members = new List<KeyValuePair<string, DataValue>>(v.Members);
                    members.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                    sb.Append('{');
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteString(sb, members[i].Key);
                        sb.Append(':');
                        WriteValue(sb, members[i].Value);
                    }
                    sb.Append('}');
                    break;
                default: throw new InvalidOperationException();
            }
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static bool TryParse(string text, out DataValue value, out string error) =>
            TryParse(text, JsonLimits.Default, out value, out error);

        public static bool TryParse(string text, JsonLimits limits, out DataValue value, out string error)
        {
            value = null;
            if (text == null) { error = "NULL_INPUT"; return false; }
            if (text.Length > limits.MaxLength) { error = "INPUT_TOO_LARGE"; return false; }
            var p = new Parser(text, limits);
            try
            {
                p.SkipWs();
                value = p.ParseValue(0);
                p.SkipWs();
                if (p.Pos != text.Length) throw new FormatException("TRAILING_DATA");
                error = null;
                return true;
            }
            catch (FormatException e)
            {
                value = null;
                error = e.Message;
                return false;
            }
        }

        private sealed class Parser
        {
            private readonly string _s;
            private readonly JsonLimits _limits;
            private int _members;
            public int Pos;

            public Parser(string s, JsonLimits limits)
            {
                _s = s;
                _limits = limits;
            }

            public void SkipWs()
            {
                while (Pos < _s.Length && (_s[Pos] == ' ' || _s[Pos] == '\t' || _s[Pos] == '\n' || _s[Pos] == '\r')) Pos++;
            }

            private char Peek() => Pos < _s.Length ? _s[Pos] : throw new FormatException("UNEXPECTED_END");

            private void Expect(string lit)
            {
                if (string.CompareOrdinal(_s, Pos, lit, 0, lit.Length) != 0) throw new FormatException("INVALID_TOKEN");
                Pos += lit.Length;
            }

            public DataValue ParseValue(int depth)
            {
                if (depth > _limits.MaxDepth) throw new FormatException("DEPTH_LIMIT");
                char c = Peek();
                switch (c)
                {
                    case '{': return ParseObject(depth);
                    case '[': return ParseArray(depth);
                    case '"': return DataValue.Of(ParseString());
                    case 't': Expect("true"); return DataValue.Of(true);
                    case 'f': Expect("false"); return DataValue.Of(false);
                    case 'n': Expect("null"); return DataValue.Null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ParseInteger();
                        throw new FormatException("INVALID_TOKEN");
                }
            }

            private DataValue ParseObject(int depth)
            {
                Pos++;
                var members = new List<KeyValuePair<string, DataValue>>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                SkipWs();
                if (Peek() == '}') { Pos++; return DataValue.Object(members); }
                while (true)
                {
                    SkipWs();
                    if (Peek() != '"') throw new FormatException("EXPECTED_KEY");
                    string key = ParseString();
                    if (!seen.Add(key)) throw new FormatException("DUPLICATE_KEY");
                    if (++_members > _limits.MaxMembers) throw new FormatException("MEMBER_LIMIT");
                    SkipWs();
                    if (Peek() != ':') throw new FormatException("EXPECTED_COLON");
                    Pos++;
                    SkipWs();
                    members.Add(new KeyValuePair<string, DataValue>(key, ParseValue(depth + 1)));
                    SkipWs();
                    char c = Peek();
                    Pos++;
                    if (c == '}') return DataValue.Object(members);
                    if (c != ',') throw new FormatException("EXPECTED_COMMA");
                }
            }

            private DataValue ParseArray(int depth)
            {
                Pos++;
                var items = new List<DataValue>();
                SkipWs();
                if (Peek() == ']') { Pos++; return DataValue.Array(items); }
                while (true)
                {
                    SkipWs();
                    if (++_members > _limits.MaxMembers) throw new FormatException("MEMBER_LIMIT");
                    items.Add(ParseValue(depth + 1));
                    SkipWs();
                    char c = Peek();
                    Pos++;
                    if (c == ']') return DataValue.Array(items);
                    if (c != ',') throw new FormatException("EXPECTED_COMMA");
                }
            }

            private DataValue ParseInteger()
            {
                int start = Pos;
                if (_s[Pos] == '-') Pos++;
                if (Pos >= _s.Length || _s[Pos] < '0' || _s[Pos] > '9') throw new FormatException("INVALID_NUMBER");
                if (_s[Pos] == '0' && Pos + 1 < _s.Length && _s[Pos + 1] >= '0' && _s[Pos + 1] <= '9') throw new FormatException("LEADING_ZERO");
                while (Pos < _s.Length && _s[Pos] >= '0' && _s[Pos] <= '9') Pos++;
                if (Pos < _s.Length && (_s[Pos] == '.' || _s[Pos] == 'e' || _s[Pos] == 'E')) throw new FormatException("NON_INTEGER_NUMBER");
                string token = _s.Substring(start, Pos - start);
                if (token == "-0") throw new FormatException("NEGATIVE_ZERO");
                if (!long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v))
                    throw new FormatException("INTEGER_OUT_OF_RANGE");
                return DataValue.Of(v);
            }

            private string ParseString()
            {
                Pos++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (Pos >= _s.Length) throw new FormatException("UNTERMINATED_STRING");
                    char c = _s[Pos++];
                    if (c == '"') break;
                    if (c < 0x20) throw new FormatException("CONTROL_CHARACTER");
                    if (c == '\\')
                    {
                        if (Pos >= _s.Length) throw new FormatException("UNTERMINATED_STRING");
                        char e = _s[Pos++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (Pos + 4 > _s.Length) throw new FormatException("INVALID_ESCAPE");
                                if (!int.TryParse(_s.Substring(Pos, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                                    throw new FormatException("INVALID_ESCAPE");
                                sb.Append((char)code);
                                Pos += 4;
                                break;
                            default: throw new FormatException("INVALID_ESCAPE");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    if (sb.Length > _limits.MaxStringLength) throw new FormatException("STRING_LIMIT");
                }
                string result = sb.ToString();
                for (int i = 0; i < result.Length; i++)
                {
                    if (char.IsHighSurrogate(result[i]))
                    {
                        if (i + 1 >= result.Length || !char.IsLowSurrogate(result[i + 1])) throw new FormatException("LONE_SURROGATE");
                        i++;
                    }
                    else if (char.IsLowSurrogate(result[i]))
                    {
                        throw new FormatException("LONE_SURROGATE");
                    }
                }
                return result;
            }
        }
    }
}
