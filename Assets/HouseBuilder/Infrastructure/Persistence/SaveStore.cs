using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Infrastructure.Persistence
{
    /// <summary>
    /// Minimal durable file abstraction. Write is NOT durable until Flush returns; Flush is the only durability point.
    /// The Unity/Android adapter must prove its implementation of these semantics with on-device crash tests (S3).
    /// </summary>
    public interface IDurableFiles
    {
        byte[] Read(string name);
        void Write(string name, byte[] bytes);
        void Flush(string name);
    }

    public sealed class OpenResult
    {
        public RecoveryKind Kind { get; internal set; }
        public ulong Generation { get; internal set; }
        public DataValue World { get; internal set; }
        public SaveIdentity Identity { get; internal set; }
        /// <summary>Highest generation seen in any valid marker (next write must exceed it, SAVE-11).</summary>
        public ulong HighestKnownGeneration { get; internal set; }
        public bool ReadOnly { get; internal set; }
        public string Error { get; internal set; }
    }

    /// <summary>
    /// A/B slot store with per-slot framed markers (SAVE-03/SAVE-11 candidate). Commit: write inactive slot, flush,
    /// read back and verify, then write and flush that slot's marker. The active slot and marker are never touched.
    /// Single writer per instance (SAVE-T19 at process level only).
    /// </summary>
    public sealed class SaveStore
    {
        private readonly IDurableFiles _files;
        private readonly string _worldId;
        private bool _writerBusy;
        private ulong _highestGeneration;
        private char _activeSlot;
        private bool _canWrite;

        public SaveStore(IDurableFiles files, string worldId)
        {
            _files = files;
            _worldId = worldId;
        }

        public static string SlotFile(char slot) => "slot" + slot + ".hbsave";
        public static string MarkerFile(char slot) => "marker" + slot + ".hbcommit";

        public OpenResult Open()
        {
            var markers = new List<MarkerFacts>();
            var slots = new Dictionary<char, SlotFacts>();
            var decoded = new Dictionary<char, (DataValue world, SaveIdentity id)>();
            ulong highest = 0;
            bool futureVersion = false;
            foreach (char s in new[] { 'A', 'B' })
            {
                var marker = CommitMarker.Decode(SafeRead(MarkerFile(s)));
                bool markerOk = marker != null && marker.WorldId == _worldId && marker.Slot == s;
                if (markerOk)
                {
                    markers.Add(new MarkerFacts(marker.Generation, marker.Revision, s, true));
                    if (marker.Generation > highest) highest = marker.Generation;
                }
                byte[] slotBytes = SafeRead(SlotFile(s));
                if (slotBytes == null || !markerOk) continue;
                var (world, id, err) = SaveEnvelope.Decode(slotBytes);
                if (err == SaveError.UnsupportedFutureVersion) futureVersion = true;
                bool ok = err == null && id.WorldId == _worldId && SaveEnvelope.Sha256Hex(slotBytes) == marker.EnvelopeSha256;
                // A slot is attributed to the generation of its own marker only when bytes hash-match that marker.
                slots[s] = new SlotFacts(marker.Generation, ok ? id.Revision : ulong.MaxValue, ok);
                if (ok) decoded[s] = (world, id);
            }

            var (kind, gen) = RecoverySelector.Select(markers, slots);
            var result = new OpenResult { Kind = kind, Generation = gen, HighestKnownGeneration = highest };
            if (futureVersion)
            {
                result.ReadOnly = true;
                result.Error = SaveError.UnsupportedFutureVersion;
            }
            if (kind != RecoveryKind.RecoveryNone)
            {
                char slot = markers.Find(m => m.Generation == gen).Slot;
                result.World = decoded[slot].world;
                result.Identity = decoded[slot].id;
                _activeSlot = slot;
            }
            _highestGeneration = highest;
            // Writing is allowed only after a clean open; recovery requires an explicit user decision (AcceptBackup).
            _canWrite = kind == RecoveryKind.Committed && !result.ReadOnly || (kind == RecoveryKind.RecoveryNone && markers.Count == 0 && !AnyBytes());
            return result;
        }

        /// <summary>Explicit player decision to continue from the older intact generation; next write exceeds all known generations.</summary>
        public void AcceptBackup(OpenResult opened)
        {
            if (opened.Kind != RecoveryKind.RecoveryWithBackup || opened.ReadOnly) throw new InvalidOperationException("nothing to accept");
            _canWrite = true;
        }

        public ulong Commit(SaveIdentity id, DataValue world, string timestamp, string appVersion)
        {
            if (!_canWrite) throw new InvalidOperationException("store not writable (recovery, read-only or not opened)");
            if (_writerBusy) throw new InvalidOperationException("WRITER_BUSY");
            if (id.WorldId != _worldId) throw new ArgumentException("world mismatch");
            _writerBusy = true;
            try
            {
                char target = _activeSlot == 'A' ? 'B' : 'A';
                ulong gen = checked(_highestGeneration + 1);
                byte[] env = SaveEnvelope.Encode(id, world, timestamp, timestamp, appVersion);
                string envSha = SaveEnvelope.Sha256Hex(env);
                _files.Write(SlotFile(target), env);
                _files.Flush(SlotFile(target));
                // Readback: byte-for-byte equality with what Encode produced. Encode output is valid by construction,
                // so re-decoding (base64 + JSON parse of the whole world) is not repeated here; Open still fully verifies.
                byte[] back = _files.Read(SlotFile(target));
                if (!BytesEqual(back, env))
                    throw new InvalidOperationException("STORAGE_FAILED: readback mismatch");
                var marker = new CommitMarker(_worldId, gen, id.Revision, target, envSha);
                _files.Write(MarkerFile(target), marker.Encode());
                _files.Flush(MarkerFile(target)); // durability point of the commit
                _highestGeneration = gen;
                _activeSlot = target;
                return gen;
            }
            finally
            {
                _writerBusy = false;
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private byte[] SafeRead(string name)
        {
            try { return _files.Read(name); }
            catch (Exception) { return null; }
        }

        private bool AnyBytes() =>
            SafeRead(SlotFile('A')) != null || SafeRead(SlotFile('B')) != null || SafeRead(MarkerFile('A')) != null || SafeRead(MarkerFile('B')) != null;
    }
}
