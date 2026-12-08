using System;
using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Infrastructure.Persistence
{
    public enum ProjectOpenStatus
    {
        /// <summary>No save files: a new project can be created with <see cref="ProjectRepository.CreateNew"/>.</summary>
        Empty,

        /// <summary>Latest committed snapshot loaded and valid; writable.</summary>
        Ready,

        /// <summary>The newest copy is damaged; an older intact copy is offered. Nothing is written until the player accepts.</summary>
        BackupOffered,

        /// <summary>Loaded for viewing only: future format, undecodable world or broken invariants. Never overwritten.</summary>
        ReadOnly,

        /// <summary>Save files exist but no copy is usable. Nothing is written.</summary>
        Unrecoverable,
    }

    public sealed class ProjectOpenResult
    {
        internal ProjectOpenResult(ProjectOpenStatus status, ProjectState state, IReadOnlyList<string> problems)
        {
            Status = status;
            State = state;
            Problems = problems;
        }

        public ProjectOpenStatus Status { get; }

        /// <summary>The loaded snapshot (null for Empty/Unrecoverable and when the payload could not be decoded).</summary>
        public ProjectState State { get; }

        /// <summary>Stable codes explaining a non-Ready status (decode error, invariant codes, save errors).</summary>
        public IReadOnlyList<string> Problems { get; }
    }

    /// <summary>
    /// IMP-12: the project-level durable store. Bridges the command coordinator (<see cref="IProjectCommitStore"/>) to the
    /// A/B <see cref="SaveStore"/>, and opens saves through <see cref="ProjectStateCodec"/> + <see cref="WorldInvariants"/>
    /// so a damaged or inconsistent world is never edited (WM-07, SAVE-07/08). Storage outcomes are classified for TX-09
    /// step 7: a failure before the commit marker write began cannot have changed the committed copy (definite failure);
    /// a failure at or after it may have (unknown, the coordinator blocks the writer until <see cref="Reopen"/>).
    /// </summary>
    public sealed class ProjectRepository : IProjectCommitStore
    {
        private readonly TrackingFiles _files;
        private readonly string _worldId;
        private readonly Func<string> _clock;
        private readonly string _appVersion;
        private SaveStore _store;
        private OpenResult _opened;
        private bool _writable;
        private string _headHash;

        /// <param name="clock">UTC timestamp for envelope metadata only; never used by domain logic (SAVE-02).</param>
        public ProjectRepository(IDurableFiles files, EntityId worldId, Func<string> clock, string appVersion)
        {
            _files = new TrackingFiles(files ?? throw new ArgumentNullException(nameof(files)));
            _worldId = worldId.ToString();
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _appVersion = appVersion ?? "0.0.0";
        }

        public ProjectOpenResult Open()
        {
            _store = new SaveStore(_files, _worldId);
            _opened = _store.Open();
            _writable = false;
            _headHash = null;
            var problems = new List<string>();
            if (_opened.Error != null) problems.Add(_opened.Error);

            if (_opened.Kind == RecoveryKind.RecoveryNone)
            {
                bool empty = _opened.HighestKnownGeneration == 0 && problems.Count == 0 && !_files.AnyExists();
                if (empty) _writable = true;
                return new ProjectOpenResult(empty ? ProjectOpenStatus.Empty : ProjectOpenStatus.Unrecoverable, null, problems);
            }

            var decoded = ProjectStateCodec.Decode(_opened.World);
            if (!decoded.IsOk)
            {
                problems.Add(decoded.Error.Code + "@" + decoded.Error.Path);
                return new ProjectOpenResult(ProjectOpenStatus.ReadOnly, null, problems);
            }
            var state = decoded.Value;
            if (state.WorldId.ToString() != _worldId || state.Revision != _opened.Identity.Revision || state.ModeId != _opened.Identity.ModeId)
                problems.Add(SaveError.IdentityMismatch);
            foreach (var v in WorldInvariants.Check(state)) problems.Add(v.Code);

            if (problems.Count == 0) _headHash = state.Data == null ? null : CanonicalJson.Sha256Hex(state.Data);
            if (_opened.ReadOnly || problems.Count > 0) return new ProjectOpenResult(ProjectOpenStatus.ReadOnly, state, problems);
            if (_opened.Kind == RecoveryKind.RecoveryWithBackup) return new ProjectOpenResult(ProjectOpenStatus.BackupOffered, state, problems);
            _writable = true;
            return new ProjectOpenResult(ProjectOpenStatus.Ready, state, problems);
        }

        /// <summary>Player chose to continue from the offered backup; the next commit gets a generation above all known ones.</summary>
        public void AcceptBackup()
        {
            _store.AcceptBackup(_opened);
            _writable = true;
        }

        /// <summary>First durable snapshot of a new project (revision 0). Only valid after Open returned Empty.</summary>
        public StoreOutcome CreateNew(ProjectState initial)
        {
            if (_opened == null || _opened.Kind != RecoveryKind.RecoveryNone || !_writable) return StoreOutcome.DefiniteFailure;
            if (initial.WorldId.ToString() != _worldId || initial.Revision != 0 || WorldInvariants.Check(initial).Count > 0)
                return StoreOutcome.DefiniteFailure;
            return Write(initial);
        }

        /// <summary>
        /// First durable snapshot of a project created by import (ProjectTransfer). Keeps the imported revision, so
        /// history and receipts stay consistent. Only valid after Open returned Empty for the new world ID.
        /// </summary>
        public StoreOutcome CreateFromImport(ProjectState imported)
        {
            if (_opened == null || _opened.Kind != RecoveryKind.RecoveryNone || !_writable || imported == null) return StoreOutcome.DefiniteFailure;
            if (imported.WorldId.ToString() != _worldId || WorldInvariants.Check(imported).Count > 0) return StoreOutcome.DefiniteFailure;
            return Write(imported);
        }

        public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision)
        {
            if (!_writable || proposed == null || proposed.WorldId.ToString() != _worldId) return StoreOutcome.DefiniteFailure;
            if (expectedRevision == ulong.MaxValue || proposed.Revision != expectedRevision + 1) return StoreOutcome.DefiniteFailure;
            return Write(proposed);
        }

        /// <summary>File that keeps the pre-migration bytes of revision <paramref name="revision"/> (SAVE-06).</summary>
        public static string MigrationBackupFile(ulong revision) => "premigration-r" + DecimalText.Format(revision) + ".json";

        /// <summary>
        /// SAVE-06: commit a migrated copy (from ProjectMigration) of the open project. The original bytes are first
        /// written to <see cref="MigrationBackupFile"/>, flushed and read back; only then is the copy committed with the
        /// same gameplay revision as a new save generation (SAVE-11, SAVE-T24). Any failure before the commit marker
        /// write leaves the original as the committed snapshot.
        /// </summary>
        public StoreOutcome CommitMigration(ProjectState original, ProjectState migrated)
        {
            if (!_writable || original == null || migrated == null) return StoreOutcome.DefiniteFailure;
            if (_headHash == null || CanonicalJson.Sha256Hex(original.Data) != _headHash) return StoreOutcome.DefiniteFailure;
            if (original.WorldId.ToString() != _worldId || migrated.WorldId != original.WorldId || migrated.ModeId != original.ModeId)
                return StoreOutcome.DefiniteFailure;
            if (migrated.Revision != original.Revision || migrated.DedupFloorRevision != original.DedupFloorRevision) return StoreOutcome.DefiniteFailure;
            if (WorldInvariants.Check(migrated).Count > 0) return StoreOutcome.DefiniteFailure;

            string name = MigrationBackupFile(original.Revision);
            var bytes = System.Text.Encoding.UTF8.GetBytes(original.ToCanonicalJson());
            try
            {
                _files.Write(name, bytes);
                _files.Flush(name);
                var back = _files.Read(name);
                if (back == null || !System.Linq.Enumerable.SequenceEqual(back, bytes)) return StoreOutcome.DefiniteFailure;
            }
            catch (Exception)
            {
                return StoreOutcome.DefiniteFailure;
            }
            return Write(migrated);
        }

        /// <summary>Bytes kept by <see cref="CommitMigration"/>, or null.</summary>
        public byte[] ReadMigrationBackup(ulong revision) => _files.Read(MigrationBackupFile(revision));

        /// <summary>After an unknown outcome: re-read what is actually durable. Feed Ready state to CommandCoordinator.Recover.</summary>
        public ProjectOpenResult Reopen() => Open();

        private StoreOutcome Write(ProjectState state)
        {
            _files.ResetTracking();
            try
            {
                _store.Commit(new SaveIdentity(_worldId, state.ModeId, state.Revision), state.Data, _clock(), _appVersion);
                _headHash = CanonicalJson.Sha256Hex(state.Data);
                return StoreOutcome.Durable;
            }
            catch (Exception)
            {
                // Before the marker write began, the active slot and marker are untouched: the old revision stands.
                if (!_files.MarkerWriteStarted) return StoreOutcome.DefiniteFailure;
                _writable = false;
                _headHash = null;
                return StoreOutcome.Unknown;
            }
        }

        /// <summary>Wraps the file adapter to know whether a commit reached its durability step (marker write).</summary>
        private sealed class TrackingFiles : IDurableFiles
        {
            private readonly IDurableFiles _inner;

            public TrackingFiles(IDurableFiles inner) { _inner = inner; }

            public bool MarkerWriteStarted { get; private set; }

            public void ResetTracking() => MarkerWriteStarted = false;

            public byte[] Read(string name) => _inner.Read(name);

            public void Write(string name, byte[] bytes)
            {
                if (name == SaveStore.MarkerFile('A') || name == SaveStore.MarkerFile('B')) MarkerWriteStarted = true;
                _inner.Write(name, bytes);
            }

            public void Flush(string name) => _inner.Flush(name);

            public bool AnyExists()
            {
                foreach (var n in new[] { SaveStore.SlotFile('A'), SaveStore.SlotFile('B'), SaveStore.MarkerFile('A'), SaveStore.MarkerFile('B') })
                {
                    try
                    {
                        if (_inner.Read(n) != null) return true;
                    }
                    catch (Exception)
                    {
                        return true; // unreadable is not "empty": never treat it as a fresh project
                    }
                }
                return false;
            }
        }
    }
}
