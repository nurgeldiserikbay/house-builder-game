using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    public enum MigrationStatus
    {
        /// <summary>Every known component is already at its current version; nothing to write.</summary>
        UpToDate,

        /// <summary>A verified migrated copy is ready; the caller commits it (backup first, SAVE-06).</summary>
        Migrated,

        /// <summary>Some component was saved by a newer version of its module: open for viewing only (MOD-08).</summary>
        ReadOnly,

        /// <summary>A component is malformed, a migration step failed or the result did not verify. Original untouched.</summary>
        Failed,
    }

    public static class MigrationError
    {
        public const string InvalidEnvelope = "COMPONENT_ENVELOPE_INVALID";
        public const string DuplicateComponent = "DUPLICATE_COMPONENT_TYPE";
        public const string NewerVersion = "COMPONENT_VERSION_NEWER";
        public const string VerifyFailed = "MIGRATION_VERIFY_FAILED";
        public const string NotIdempotent = "MIGRATION_NOT_IDEMPOTENT";
        public const string RevisionExhausted = "REVISION_EXHAUSTED";
    }

    public readonly struct MigrationProblem
    {
        public MigrationProblem(string code, string path, string typeId = null)
        {
            Code = code;
            Path = path;
            TypeId = typeId;
        }

        public string Code { get; }

        /// <summary>JSON path of the envelope, e.g. scene.entities[3].components[0].</summary>
        public string Path { get; }

        public string TypeId { get; }
        public override string ToString() => Code + "@" + Path + (TypeId == null ? "" : " " + TypeId);
    }

    public sealed class MigrationResult
    {
        internal MigrationResult(MigrationStatus status, ProjectState original, ProjectState state, int migratedEnvelopes,
            IReadOnlyList<MigrationProblem> problems, IReadOnlyList<string> unknownTypes, IReadOnlyList<EntityId> lockedEntities)
        {
            Status = status;
            Original = original;
            State = state;
            MigratedEnvelopes = migratedEnvelopes;
            Problems = problems;
            UnknownTypes = unknownTypes;
            LockedEntities = lockedEntities;
        }

        public MigrationStatus Status { get; }
        public ProjectState Original { get; }

        /// <summary>The migrated copy for <see cref="MigrationStatus.Migrated"/>; otherwise the original, unchanged.</summary>
        public ProjectState State { get; }

        public int MigratedEnvelopes { get; }
        public IReadOnlyList<MigrationProblem> Problems { get; }

        /// <summary>Component types no registered module owns (module absent or disabled). Kept verbatim (MOD-T04).</summary>
        public IReadOnlyList<string> UnknownTypes { get; }

        /// <summary>Entities carrying an unknown component: shown, saved, but not editable (MOD-08).</summary>
        public IReadOnlyList<EntityId> LockedEntities { get; }
    }

    /// <summary>
    /// IMP-10 / SAVE-06: brings every component envelope of a loaded project to its module's current version.
    /// Works on a copy: the original snapshot is never modified, and any problem returns it as is (MIG-T02).
    /// Envelopes are found in the personal and order scenes (entity components, moduleStates) and in undo/redo
    /// history records, so history stays applicable after migration (MIG-T07). Unknown types and unknown members are
    /// kept byte for byte (MIG-T03, MIG-T06). The migrated copy gets revision + 1, is re-decoded and checked against
    /// <see cref="WorldInvariants"/>, and must be a fixed point of a second run (MIG-T01). Migrations are pure data
    /// transforms; they never run gameplay commands, use the clock or touch storage.
    /// </summary>
    public static class ProjectMigration
    {
        public static MigrationResult Run(ProjectState original, ModuleRegistry registry)
        {
            if (original == null) throw new ArgumentNullException(nameof(original));
            if (registry == null) throw new ArgumentNullException(nameof(registry));

            var walk = new Walk(registry);
            var data = walk.Project(original.Data);
            var unknown = new List<string>(walk.Unknown);
            var locked = new List<EntityId>();
            foreach (var id in walk.Locked) locked.Add(EntityId.Parse(id));

            MigrationResult Done(MigrationStatus s, ProjectState st, IReadOnlyList<MigrationProblem> p) =>
                new MigrationResult(s, original, st, s == MigrationStatus.Migrated ? walk.Migrated : 0, p, unknown, locked);

            if (walk.Problems.Count > 0)
            {
                bool onlyNewer = walk.Problems.TrueForAll(p => p.Code == MigrationError.NewerVersion);
                return Done(onlyNewer ? MigrationStatus.ReadOnly : MigrationStatus.Failed, original, walk.Problems);
            }
            if (walk.Migrated == 0) return Done(MigrationStatus.UpToDate, original, walk.Problems);

            // Verify the copy before anyone may commit it.
            if (original.Revision == ulong.MaxValue)
                return Done(MigrationStatus.Failed, original, new[] { new MigrationProblem(MigrationError.RevisionExhausted, "revision") });
            data = data.With("revision", DataValue.Of(DecimalText.Format(original.Revision + 1)));
            var decoded = ProjectStateCodec.Decode(data);
            if (!decoded.IsOk)
                return Done(MigrationStatus.Failed, original,
                    new[] { new MigrationProblem(MigrationError.VerifyFailed, decoded.Error.Path, decoded.Error.Code) });
            var violations = WorldInvariants.Check(decoded.Value);
            if (violations.Count > 0)
            {
                var problems = new List<MigrationProblem>();
                foreach (var v in violations) problems.Add(new MigrationProblem(MigrationError.VerifyFailed, "invariants", v.Code));
                return Done(MigrationStatus.Failed, original, problems);
            }
            var again = new Walk(registry);
            again.Project(decoded.Value.Data);
            if (again.Migrated != 0 || again.Problems.Count != 0)
                return Done(MigrationStatus.Failed, original, new[] { new MigrationProblem(MigrationError.NotIdempotent, "") });
            return Done(MigrationStatus.Migrated, decoded.Value, walk.Problems);
        }

        /// <summary>True when every envelope on the entity value is owned by a registered module at a supported version.</summary>
        public static bool IsEditable(DataValue entity, ModuleRegistry registry)
        {
            var comps = entity?.Get("components");
            if (comps == null || comps.Kind != DataKind.Array) return true;
            foreach (var item in comps.Items)
            {
                var env = ComponentEnvelope.FromData(item);
                if (env == null || !registry.Codecs.TryGetValue(env.TypeId, out var codec) || env.SchemaVersion > codec.CurrentVersion)
                    return false;
            }
            return true;
        }

        /// <summary>Copy-on-write traversal; an unchanged subtree is returned as the same instance (byte-identical).</summary>
        private sealed class Walk
        {
            private readonly ModuleRegistry _registry;

            public Walk(ModuleRegistry registry) { _registry = registry; }

            public readonly List<MigrationProblem> Problems = new List<MigrationProblem>();
            public readonly SortedSet<string> Unknown = new SortedSet<string>(StringComparer.Ordinal);
            public readonly SortedSet<string> Locked = new SortedSet<string>(StringComparer.Ordinal);
            public int Migrated;

            public DataValue Project(DataValue root)
            {
                var result = root;
                result = Replace(result, "scene", Scene(root.Get("scene"), "scene", true));
                var orders = root.Get("orders");
                if (orders != null && orders.Kind == DataKind.Array)
                    result = Replace(result, "orders", MapArray(orders, (o, i) =>
                        Replace(o, "scene", Scene(o.Get("scene"), "orders[" + i + "].scene", true))));
                result = Replace(result, "undoHistory", History(root.Get("undoHistory"), "undoHistory"));
                result = Replace(result, "redoHistory", History(root.Get("redoHistory"), "redoHistory"));
                return result;
            }

            private DataValue Scene(DataValue scene, string path, bool live)
            {
                if (scene == null || scene.Kind != DataKind.Object) return scene;
                var result = scene;
                var entities = scene.Get("entities");
                if (entities != null && entities.Kind == DataKind.Array)
                    result = Replace(result, "entities", MapArray(entities, (e, i) => Entity(e, path + ".entities[" + i + "]", live)));
                result = Replace(result, "moduleStates", Envelopes(scene.Get("moduleStates"), path + ".moduleStates", out _));
                return result;
            }

            private DataValue Entity(DataValue entity, string path, bool live)
            {
                if (entity == null || entity.Kind != DataKind.Object) return entity;
                var comps = Envelopes(entity.Get("components"), path + ".components", out bool hasUnknown);
                if (hasUnknown && live)
                {
                    var id = entity.Get("entityId");
                    if (id?.Kind == DataKind.String) Locked.Add(id.String);
                }
                return Replace(entity, "components", comps);
            }

            private DataValue History(DataValue entries, string path)
            {
                if (entries == null || entries.Kind != DataKind.Array) return entries;
                return MapArray(entries, (entry, i) =>
                {
                    var cs = entry?.Get("changeSet");
                    var changes = cs?.Get("changes");
                    if (changes == null || changes.Kind != DataKind.Array) return entry;
                    string p = path + "[" + i + "].changeSet.changes";
                    var newChanges = MapArray(changes, (c, j) =>
                    {
                        if (c?.Get("collectionId")?.String != ChangeSet.EntitiesCollection) return c;
                        var r = c;
                        r = Replace(r, "before", Entity(c.Get("before"), p + "[" + j + "].before", false));
                        r = Replace(r, "after", Entity(c.Get("after"), p + "[" + j + "].after", false));
                        return r;
                    });
                    return Replace(entry, "changeSet", Replace(cs, "changes", newChanges));
                });
            }

            private DataValue Envelopes(DataValue list, string path, out bool hasUnknown)
            {
                hasUnknown = false;
                if (list == null || list.Kind != DataKind.Array) return list;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                bool unknownSeen = false;
                var result = MapArray(list, (item, i) =>
                {
                    string p = path + "[" + i + "]";
                    var env = ComponentEnvelope.FromData(item);
                    if (env == null)
                    {
                        Problems.Add(new MigrationProblem(MigrationError.InvalidEnvelope, p));
                        return item;
                    }
                    if (!seen.Add(env.TypeId))
                    {
                        Problems.Add(new MigrationProblem(MigrationError.DuplicateComponent, p, env.TypeId));
                        return item;
                    }
                    var (status, upgraded, error) = ComponentDecoder.Upgrade(_registry, env);
                    switch (status)
                    {
                        case EnvelopeStatus.UnknownTypePreserved:
                            Unknown.Add(env.TypeId);
                            unknownSeen = true;
                            return item;
                        case EnvelopeStatus.NewerVersionReadOnly:
                            Problems.Add(new MigrationProblem(MigrationError.NewerVersion, p, env.TypeId));
                            return item;
                        case EnvelopeStatus.Invalid:
                            Problems.Add(new MigrationProblem(error ?? MigrationError.InvalidEnvelope, p, env.TypeId));
                            return item;
                        default:
                            if (upgraded.SchemaVersion == env.SchemaVersion) return item; // keep the original bytes
                            Migrated++;
                            return upgraded.ToData();
                    }
                });
                hasUnknown = unknownSeen;
                return result;
            }

            private static DataValue MapArray(DataValue array, Func<DataValue, int, DataValue> map)
            {
                List<DataValue> copy = null;
                for (int i = 0; i < array.Items.Count; i++)
                {
                    var before = array.Items[i];
                    var after = map(before, i);
                    if (copy == null && !ReferenceEquals(before, after))
                    {
                        copy = new List<DataValue>(array.Items.Count);
                        for (int k = 0; k < i; k++) copy.Add(array.Items[k]);
                    }
                    copy?.Add(after);
                }
                return copy == null ? array : DataValue.Array(copy);
            }

            private static DataValue Replace(DataValue obj, string key, DataValue value)
            {
                if (obj == null || obj.Kind != DataKind.Object) return obj;
                return ReferenceEquals(obj.Get(key), value) ? obj : obj.With(key, value);
            }
        }
    }
}
