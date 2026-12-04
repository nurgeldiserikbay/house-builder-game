using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Infrastructure.Persistence
{
    public static class SaveError
    {
        public const string InvalidEnvelope = "INVALID_ENVELOPE";
        public const string UnsupportedFutureVersion = "UNSUPPORTED_FUTURE_VERSION";
        public const string InvalidBase64 = "INVALID_BASE64";
        public const string LengthMismatch = "LENGTH_MISMATCH";
        public const string ChecksumMismatch = "CHECKSUM_MISMATCH";
        public const string InvalidPayload = "INVALID_PAYLOAD";
        public const string IdentityMismatch = "IDENTITY_MISMATCH";
        public const string TooLarge = "TOO_LARGE";
    }

    public sealed class SaveIdentity
    {
        public SaveIdentity(string worldId, string modeId, ulong revision)
        {
            WorldId = worldId;
            ModeId = modeId;
            Revision = revision;
        }

        public string WorldId { get; }
        public string ModeId { get; }
        public ulong Revision { get; }
    }

    /// <summary>
    /// save-envelope.v1 (SAVE-02, DATA_CONTRACTS): base64 UTF-8 JSON payload, payloadLength and SHA-256 of the
    /// decoded bytes. The payload world must carry the same worldId/modeId/revision. Detects accidental corruption only.
    /// </summary>
    public static class SaveEnvelope
    {
        /// <summary>Prototype ceilings from SECURITY.md (S3/S5): envelope 64 MiB, decoded payload 32 MiB, node budget 2 million.</summary>
        public const int MaxEnvelopeBytes = 64 * 1024 * 1024;
        public const int MaxPayloadBytes = 32 * 1024 * 1024;
        public const int MaxWorldNodes = 2_000_000;

        /// <summary>
        /// The envelope carries the whole world as one base64 string, so its parse limits must follow MaxPayloadBytes,
        /// not the general 1 MiB string / 16 MiB document defaults (a ~1 MB world failed readback on device, IMP-03).
        /// </summary>
        private static readonly JsonLimits EnvelopeLimits = new JsonLimits
        {
            MaxDepth = 4,
            MaxLength = MaxEnvelopeBytes,
            MaxStringLength = (MaxPayloadBytes + 2) / 3 * 4,
            MaxMembers = 64,
        };

        /// <summary>
        /// World payload: document up to MaxPayloadBytes and up to MaxWorldNodes members+items in total. The general
        /// 100k default rejected realistic stress-size worlds (~30k entities) on readback, i.e. made them unsavable.
        /// </summary>
        private static readonly JsonLimits WorldLimits = new JsonLimits { MaxLength = MaxPayloadBytes, MaxMembers = MaxWorldNodes };

        public static byte[] Encode(SaveIdentity id, DataValue world, string createdAt, string updatedAt, string appVersion)
        {
            byte[] raw = Utf8.GetBytes(CanonicalJson.Write(world));
            if (raw.Length > MaxPayloadBytes) throw new InvalidOperationException(SaveError.TooLarge);
            var env = DataValue.Object(new[]
            {
                M("magic", DataValue.Of("HB-SAVE")),
                M("formatVersion", DataValue.Of(1)),
                M("worldId", DataValue.Of(id.WorldId)),
                M("revision", DataValue.Of(id.Revision.ToString(CultureInfo.InvariantCulture))),
                M("modeId", DataValue.Of(id.ModeId)),
                M("createdAt", DataValue.Of(createdAt)),
                M("updatedAt", DataValue.Of(updatedAt)),
                M("appVersion", DataValue.Of(appVersion)),
                M("payloadLength", DataValue.Of(raw.Length.ToString(CultureInfo.InvariantCulture))),
                M("checksum", DataValue.Of(Sha256Hex(raw))),
                M("payloadEncoding", DataValue.Of("base64-utf8-json")),
                M("payload", DataValue.Of(Convert.ToBase64String(raw))),
            });
            return Utf8.GetBytes(CanonicalJson.Write(env));
        }

        /// <summary>Verify bytes and return the decoded world payload; any failure returns an error code, never partial data.</summary>
        public static (DataValue world, SaveIdentity id, string error) Decode(byte[] bytes)
        {
            if (bytes == null) return (null, null, SaveError.InvalidEnvelope);
            if (bytes.Length > MaxEnvelopeBytes) return (null, null, SaveError.TooLarge);
            string text;
            try { text = Utf8.GetString(bytes); }
            catch (ArgumentException) { return (null, null, SaveError.InvalidEnvelope); }
            if (!CanonicalJson.TryParse(text, EnvelopeLimits, out var env, out _) || env.Kind != DataKind.Object) return (null, null, SaveError.InvalidEnvelope);

            if (Str(env, "magic") != "HB-SAVE") return (null, null, SaveError.InvalidEnvelope);
            var fv = env.Get("formatVersion");
            if (fv?.Kind != DataKind.Integer) return (null, null, SaveError.InvalidEnvelope);
            if (fv.Integer > 1) return (null, null, SaveError.UnsupportedFutureVersion);
            if (fv.Integer != 1) return (null, null, SaveError.InvalidEnvelope);

            string worldId = Str(env, "worldId"), modeId = Str(env, "modeId"), checksum = Str(env, "checksum"), payload = Str(env, "payload");
            if (worldId == null || modeId == null || checksum == null || payload == null || Str(env, "payloadEncoding") != "base64-utf8-json" ||
                Str(env, "createdAt") == null || Str(env, "updatedAt") == null || Str(env, "appVersion") == null ||
                !TryU64(Str(env, "revision"), out ulong revision) || !TryU64(Str(env, "payloadLength"), out ulong length) ||
                env.Members.Count != 12)
                return (null, null, SaveError.InvalidEnvelope);
            if (modeId != "creative" && modeId != "progression") return (null, null, SaveError.InvalidEnvelope);
            if (length > MaxPayloadBytes) return (null, null, SaveError.TooLarge);

            byte[] raw;
            try { raw = Convert.FromBase64String(payload); }
            catch (FormatException) { return (null, null, SaveError.InvalidBase64); }
            if (Convert.ToBase64String(raw) != payload) return (null, null, SaveError.InvalidBase64); // strict canonical base64
            if ((ulong)raw.Length != length) return (null, null, SaveError.LengthMismatch);
            if (!FixedTimeEquals(Sha256Hex(raw), checksum)) return (null, null, SaveError.ChecksumMismatch);

            string worldText;
            try { worldText = Utf8.GetString(raw); }
            catch (ArgumentException) { return (null, null, SaveError.InvalidPayload); }
            if (!CanonicalJson.TryParse(worldText, WorldLimits, out var world, out _) || world.Kind != DataKind.Object) return (null, null, SaveError.InvalidPayload);
            if (Str(world, "worldId") != worldId || Str(world, "modeId") != modeId ||
                !TryU64(Str(world, "revision"), out ulong wr) || wr != revision)
                return (null, null, SaveError.IdentityMismatch);
            return (world, new SaveIdentity(worldId, modeId, revision), null);
        }

        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(bytes);
                var sb = new StringBuilder(64);
                foreach (var b in h) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        internal static bool TryU64(string s, out ulong v)
        {
            v = 0;
            if (string.IsNullOrEmpty(s) || s.Length > 20 || (s.Length > 1 && s[0] == '0')) return false;
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v);
        }

        internal static string Str(DataValue obj, string key)
        {
            var v = obj.Get(key);
            return v?.Kind == DataKind.String ? v.String : null;
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static KeyValuePair<string, DataValue> M(string k, DataValue v) => new KeyValuePair<string, DataValue>(k, v);
    }
}
