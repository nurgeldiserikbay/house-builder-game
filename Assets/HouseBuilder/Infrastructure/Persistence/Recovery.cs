using System.Collections.Generic;

namespace HouseBuilder.Infrastructure.Persistence
{
    public enum RecoveryKind
    {
        /// <summary>Latest committed generation is intact: open normally.</summary>
        Committed,
        /// <summary>A newer marker points to a damaged slot: offer the older intact generation, write nothing automatically.</summary>
        RecoveryWithBackup,
        /// <summary>No intact committed generation: recovery/export screen, keep original bytes.</summary>
        RecoveryNone,
    }

    public readonly struct MarkerFacts
    {
        public MarkerFacts(ulong generation, ulong revision, char slot, bool valid)
        {
            Generation = generation;
            Revision = revision;
            Slot = slot;
            Valid = valid;
        }

        public ulong Generation { get; }
        public ulong Revision { get; }
        public char Slot { get; }
        public bool Valid { get; }
    }

    public readonly struct SlotFacts
    {
        public SlotFacts(ulong generation, ulong revision, bool valid)
        {
            Generation = generation;
            Revision = revision;
            Valid = valid;
        }

        public ulong Generation { get; }
        public ulong Revision { get; }
        /// <summary>Envelope verified and its hash equals the marker's envelopeSha256 (for real bytes).</summary>
        public bool Valid { get; }
    }

    /// <summary>SAVE-11 selection: highest valid marker whose slot is intact and matches; duplicate generations are not guessed.</summary>
    public static class RecoverySelector
    {
        public static (RecoveryKind kind, ulong generation) Select(IReadOnlyList<MarkerFacts> markers, IReadOnlyDictionary<char, SlotFacts> slots)
        {
            var valid = new List<MarkerFacts>();
            var gens = new HashSet<ulong>();
            foreach (var m in markers)
            {
                if (!m.Valid) continue;
                if (!gens.Add(m.Generation)) return (RecoveryKind.RecoveryNone, 0);
                valid.Add(m);
            }
            if (valid.Count == 0) return (RecoveryKind.RecoveryNone, 0);
            valid.Sort((a, b) => b.Generation.CompareTo(a.Generation));
            ulong latest = valid[0].Generation;
            foreach (var m in valid)
            {
                if (slots.TryGetValue(m.Slot, out var s) && s.Valid && s.Generation == m.Generation && s.Revision == m.Revision)
                    return (m.Generation == latest ? RecoveryKind.Committed : RecoveryKind.RecoveryWithBackup, m.Generation);
            }
            return (RecoveryKind.RecoveryNone, 0);
        }
    }
}
