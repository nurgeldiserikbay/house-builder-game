using System.Collections.Generic;
using System.Globalization;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Infrastructure.Persistence
{
    /// <summary>
    /// commit-marker.v1 record with integrity framing (SAVE-11; framing is an S3 candidate):
    /// bytes = canonical JSON + "\n" + SHA-256(canonical JSON) + "\n". A torn or edited marker fails the frame check.
    /// </summary>
    public sealed class CommitMarker
    {
        public CommitMarker(string worldId, ulong generation, ulong revision, char slot, string envelopeSha256)
        {
            WorldId = worldId;
            Generation = generation;
            Revision = revision;
            Slot = slot;
            EnvelopeSha256 = envelopeSha256;
        }

        public string WorldId { get; }
        public ulong Generation { get; }
        public ulong Revision { get; }
        public char Slot { get; }
        public string EnvelopeSha256 { get; }

        public byte[] Encode()
        {
            var v = DataValue.Object(new[]
            {
                new KeyValuePair<string, DataValue>("magic", DataValue.Of("HB-COMMIT")),
                new KeyValuePair<string, DataValue>("formatVersion", DataValue.Of(1)),
                new KeyValuePair<string, DataValue>("worldId", DataValue.Of(WorldId)),
                new KeyValuePair<string, DataValue>("generation", DataValue.Of(Generation.ToString(CultureInfo.InvariantCulture))),
                new KeyValuePair<string, DataValue>("revision", DataValue.Of(Revision.ToString(CultureInfo.InvariantCulture))),
                new KeyValuePair<string, DataValue>("slot", DataValue.Of(Slot.ToString())),
                new KeyValuePair<string, DataValue>("envelopeSha256", DataValue.Of(EnvelopeSha256)),
            });
            string json = CanonicalJson.Write(v);
            return SaveEnvelope.Utf8.GetBytes(json + "\n" + SaveEnvelope.Sha256Hex(SaveEnvelope.Utf8.GetBytes(json)) + "\n");
        }

        public static CommitMarker Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > 4096) return null;
            string text;
            try { text = SaveEnvelope.Utf8.GetString(bytes); }
            catch (System.ArgumentException) { return null; }
            var parts = text.Split('\n');
            if (parts.Length != 3 || parts[2].Length != 0) return null;
            if (SaveEnvelope.Sha256Hex(SaveEnvelope.Utf8.GetBytes(parts[0])) != parts[1]) return null;
            if (!CanonicalJson.TryParse(parts[0], out var v, out _) || v.Kind != DataKind.Object || v.Members.Count != 7) return null;
            if (SaveEnvelope.Str(v, "magic") != "HB-COMMIT" || v.Get("formatVersion")?.Kind != DataKind.Integer || v.Get("formatVersion").Integer != 1) return null;
            string slot = SaveEnvelope.Str(v, "slot"), world = SaveEnvelope.Str(v, "worldId"), hash = SaveEnvelope.Str(v, "envelopeSha256");
            if ((slot != "A" && slot != "B") || world == null || hash == null || hash.Length != 64) return null;
            if (!SaveEnvelope.TryU64(SaveEnvelope.Str(v, "generation"), out ulong gen) || !SaveEnvelope.TryU64(SaveEnvelope.Str(v, "revision"), out ulong rev)) return null;
            return new CommitMarker(world, gen, rev, slot[0], hash);
        }
    }
}
