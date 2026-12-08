using System;
using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Infrastructure.Persistence
{
    public enum ImportStatus
    {
        /// <summary>A verified copy with a new identity, ready for <see cref="ProjectRepository.CreateFromImport"/>.</summary>
        Writable,

        /// <summary>The file is intact but cannot become an editable copy (newer data, unsafe remap): view the original only.</summary>
        ReadOnly,

        /// <summary>Not accepted at all (size, checksum, format, invariants, currency). Nothing was created.</summary>
        Rejected,
    }

    public static class ImportError
    {
        public const string Envelope = "IMPORT_ENVELOPE";
        public const string World = "IMPORT_WORLD";
        public const string IdentityMismatch = "IMPORT_IDENTITY_MISMATCH";
        public const string Invariant = "IMPORT_INVARIANT";
        public const string Migration = "IMPORT_MIGRATION";
        public const string CurrencyNotImportable = "IMPORT_CURRENCY_NOT_IMPORTABLE";
        public const string SameIdentity = "IMPORT_SAME_IDENTITY";
    }

    public sealed class ImportResult
    {
        internal ImportResult(ImportStatus status, ProjectState state, IReadOnlyList<string> problems)
        {
            Status = status;
            State = state;
            Problems = problems;
        }

        public ImportStatus Status { get; }

        /// <summary>Writable: the remapped copy. ReadOnly: the original (decoded) for viewing. Rejected: null.</summary>
        public ProjectState State { get; }

        public IReadOnlyList<string> Problems { get; }
    }

    /// <summary>
    /// IMP-12 / SAVE-08 / SAVE-12: export and import of a whole local project. The export file is a save envelope
    /// (version, length, SHA-256 checksum; the world carries its catalogLock as the content manifest). Import treats the
    /// file as untrusted: envelope limits and checksum first, then world decoding, identity and invariants, component
    /// migration, a currency allow-list (no premium carried over, SAVE-T15), and a typed remap to a new project identity.
    /// It never touches an existing project: the result is a new state for a new repository (SEC-T20).
    /// </summary>
    public static class ProjectTransfer
    {
        /// <summary>Exported bytes. The exporting project is not changed.</summary>
        public static byte[] Export(ProjectState state, string nowUtc, string appVersion)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            return SaveEnvelope.Encode(new SaveIdentity(state.WorldId.ToString(), state.ModeId, state.Revision), state.Data, nowUtc, nowUtc,
                appVersion ?? "0.0.0");
        }

        /// <param name="newWorldId">Identity of the new local project (caller-generated; never the source's).</param>
        /// <param name="importableCurrencies">Currencies a copy may keep (the soft currency). Anything else rejects the import.</param>
        public static ImportResult Import(byte[] bytes, EntityId newWorldId, ModuleRegistry registry, ICollection<string> importableCurrencies)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (importableCurrencies == null) throw new ArgumentNullException(nameof(importableCurrencies));
            var problems = new List<string>();
            ImportResult Reject(string code)
            {
                problems.Add(code);
                return new ImportResult(ImportStatus.Rejected, null, problems);
            }

            var (world, identity, error) = SaveEnvelope.Decode(bytes);
            if (error != null) return Reject(ImportError.Envelope + ":" + error);
            var decoded = ProjectStateCodec.Decode(world);
            if (!decoded.IsOk) return Reject(ImportError.World + ":" + decoded.Error.Code + "@" + decoded.Error.Path);
            var source = decoded.Value;
            if (source.WorldId.ToString() != identity.WorldId || source.ModeId != identity.ModeId || source.Revision != identity.Revision)
                return Reject(ImportError.IdentityMismatch);
            if (source.WorldId == newWorldId) return Reject(ImportError.SameIdentity);
            var violations = WorldInvariants.Check(source);
            if (violations.Count > 0) return Reject(ImportError.Invariant + ":" + violations[0].Code);

            foreach (var scene in source.AllScenes())
                foreach (var w in scene.Data.Get("wallets").Items)
                    if (!importableCurrencies.Contains(w.Get("currencyId")?.String))
                        return Reject(ImportError.CurrencyNotImportable + ":" + w.Get("currencyId")?.String);
            foreach (var e in source.Data.Get("ledger")?.Items ?? new Core.Contracts.Data.DataValue[0])
                if (!importableCurrencies.Contains(e.Get("currencyId")?.String))
                    return Reject(ImportError.CurrencyNotImportable + ":" + e.Get("currencyId")?.String);

            var migration = ProjectMigration.Run(source, registry);
            if (migration.Status == MigrationStatus.Failed)
            {
                foreach (var p in migration.Problems) problems.Add(ImportError.Migration + ":" + p);
                return new ImportResult(ImportStatus.Rejected, null, problems);
            }
            if (migration.Status == MigrationStatus.ReadOnly)
            {
                foreach (var p in migration.Problems) problems.Add(ImportError.Migration + ":" + p);
                return new ImportResult(ImportStatus.ReadOnly, source, problems);
            }

            var remap = ProjectRemap.Run(migration.State, newWorldId, registry);
            if (!remap.IsOk)
            {
                foreach (var p in remap.Problems) problems.Add(p.ToString());
                return new ImportResult(ImportStatus.ReadOnly, source, problems); // SAVE-T26: view the original only
            }
            return new ImportResult(ImportStatus.Writable, remap.State, problems);
        }
    }
}
