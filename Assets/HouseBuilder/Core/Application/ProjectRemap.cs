using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    public static class RemapError
    {
        /// <summary>An ID-shaped string sits where no typed visitor owns it: it cannot be remapped safely.</summary>
        public const string UnmappedId = "UNMAPPED_ID";

        /// <summary>A component payload holds IDs but its type is unknown or its codec cannot remap.</summary>
        public const string ComponentNotRemappable = "COMPONENT_NOT_REMAPPABLE";

        /// <summary>A history change touches a collection the visitor does not know.</summary>
        public const string UnknownCollection = "UNKNOWN_COLLECTION";

        public const string VerifyFailed = "REMAP_VERIFY_FAILED";
    }

    public sealed class RemapResult
    {
        internal RemapResult(ProjectState state, IReadOnlyList<MigrationProblem> problems)
        {
            State = state;
            Problems = problems;
        }

        /// <summary>The copy with every project ID replaced; null when <see cref="Problems"/> is not empty.</summary>
        public ProjectState State { get; }

        public IReadOnlyList<MigrationProblem> Problems { get; }
        public bool IsOk => State != null;
    }

    /// <summary>
    /// SAVE-12 typed ID remap for a project copy/import. Every ID field known from world-state.v1 and its referenced
    /// schemas (scenes, entities and their references, inventory, wallets, orders, receipts, ledger, quests, reward
    /// claims, unlocks, undo/redo records) is rewritten through one consistent map: the old root ID becomes the new
    /// world ID, every other ID becomes UUIDv5(newWorldId, "import/" + old). Components remap through their codec
    /// (<see cref="IComponentRemapper"/>). Nothing is replaced by "looks like a UUID": instead, after the typed pass any
    /// ID-shaped string the visitor did not produce is reported, and the copy is refused (SAVE-T26). Semantic keys
    /// (questId, cycleId, unlockId, definition refs) are not IDs and stay as they are, so reward history and claims
    /// keep their meaning (SAVE-T25).
    /// </summary>
    public static class ProjectRemap
    {
        private static readonly Regex UuidShape = new Regex(
            "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");

        public static RemapResult Run(ProjectState source, EntityId newWorldId, ModuleRegistry registry)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            var v = new Visitor(source.WorldId.ToString(), newWorldId, registry);
            var data = v.Root(source.Data);
            if (v.Problems.Count == 0) v.ScanLeftovers(data, "");
            if (v.Problems.Count > 0) return new RemapResult(null, v.Problems);

            var decoded = ProjectStateCodec.Decode(data);
            if (!decoded.IsOk)
                return new RemapResult(null, new[] { new MigrationProblem(RemapError.VerifyFailed, decoded.Error.Path, decoded.Error.Code) });
            var problems = new List<MigrationProblem>();
            foreach (var violation in WorldInvariants.Check(decoded.Value))
                problems.Add(new MigrationProblem(RemapError.VerifyFailed, "invariants", violation.Code));
            return problems.Count > 0 ? new RemapResult(null, problems) : new RemapResult(decoded.Value, problems);
        }

        private sealed class Visitor
        {
            private readonly string _oldRoot;
            private readonly EntityId _newRoot;
            private readonly ModuleRegistry _registry;
            private readonly Dictionary<string, string> _map = new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly HashSet<string> _produced = new HashSet<string>(StringComparer.Ordinal);
            public readonly List<MigrationProblem> Problems = new List<MigrationProblem>();

            public Visitor(string oldRoot, EntityId newRoot, ModuleRegistry registry)
            {
                _oldRoot = oldRoot;
                _newRoot = newRoot;
                _registry = registry;
            }

            /// <summary>Consistent old -> new mapping; values that are not canonical IDs are left for the leftover scan.</summary>
            public string Map(string old)
            {
                if (old == null || !EntityId.TryParse(old, out _)) return old;
                if (_map.TryGetValue(old, out var known)) return known;
                string fresh = old == _oldRoot ? _newRoot.ToString() : DeterministicIds.Derive(_newRoot, "import/" + old).ToString();
                _map[old] = fresh;
                _produced.Add(fresh);
                return fresh;
            }

            // ---------------------------------------------------------------- typed visitor (world-state.v1)

            public DataValue Root(DataValue root)
            {
                var r = Ids(root, "worldId");
                r = Sub(r, "scene", s => Scene(s));
                r = Each(r, "orders", o => Sub(Ids(o, "orderId"), "scene", Scene));
                r = Each(r, "appliedCommands", c => Ids(c, "actorId", "commandId", "projectId"));
                r = Each(r, "ledger", e => Ids(e, "accountId", "commandId", "entryId", "transactionId"));
                r = Each(r, "questStates", q => Ids(q, "questInstanceId", "rewardClaimId", "scopeInstanceId"));
                r = Each(r, "rewardClaims", c => Ids(c, "claimId", "scopeInstanceId"));
                r = Each(r, "unlocks", u => Ids(u, "sourceClaimId"));
                r = Each(r, "undoHistory", h => History(h, "undoHistory"));
                r = Each(r, "redoHistory", h => History(h, "redoHistory"));
                return r;
            }

            private DataValue Scene(DataValue scene)
            {
                var r = Ids(scene, "worldId");
                r = Each(r, "entities", Entity);
                r = Each(r, "inventory", e =>
                {
                    var x = Ids(e, "entryId", "rootInstanceId");
                    x = Sub(x, "member", m => Ids(m, "instanceId", "parentInstanceId"));
                    return Each(x, "members", m => Ids(m, "instanceId", "parentInstanceId"));
                });
                r = Each(r, "wallets", w => Ids(w, "accountId"));
                r = Sub(r, "moduleStates", list => Envelopes(list, "moduleStates"));
                return r;
            }

            private DataValue Entity(DataValue e)
            {
                var r = Ids(e, "entityId", "ownerId", "startNodeId", "endNodeId", "levelId", "terrainId");
                r = Sub(r, "attachment", a => Ids(a, "providerEntityId"));
                r = Sub(r, "surfaceRef", s => Ids(s, "providerEntityId"));
                r = Sub(r, "finishRefs", list => IdArray(list));
                r = Sub(r, "components", list => Envelopes(list, "components"));
                return r;
            }

            private DataValue History(DataValue h, string path)
            {
                var r = Ids(h, "historyEntryId", "originalCommandId");
                r = Sub(r, "originalQuote", q => Ids(q, "quoteId"));
                return Sub(r, "changeSet", cs =>
                {
                    var x = Ids(cs, "changeSetId", "commandId");
                    return Each(x, "changes", c =>
                    {
                        if (c.Get("collectionId")?.String != ChangeSet.EntitiesCollection)
                        {
                            Problems.Add(new MigrationProblem(RemapError.UnknownCollection, path, c.Get("collectionId")?.String));
                            return c;
                        }
                        var y = Ids(c, "recordId", "scopeId");
                        y = Sub(y, "before", b => b.Kind == DataKind.Object ? Entity(b) : b);
                        return Sub(y, "after", a => a.Kind == DataKind.Object ? Entity(a) : a);
                    });
                });
            }

            private DataValue Envelopes(DataValue list, string path)
            {
                if (list.Kind != DataKind.Array) return list;
                var items = new List<DataValue>(list.Items.Count);
                foreach (var item in list.Items)
                {
                    var env = ComponentEnvelope.FromData(item);
                    if (env == null || !ContainsIdShape(env.Payload))
                    {
                        items.Add(item); // nothing to remap; a malformed envelope is caught by migration/decoding
                        continue;
                    }
                    if (_registry.Codecs.TryGetValue(env.TypeId, out var codec) && codec is IComponentRemapper remapper &&
                        env.SchemaVersion == codec.CurrentVersion)
                    {
                        var payload = remapper.RemapIds(env.Payload, Map);
                        items.Add(new ComponentEnvelope(env.TypeId, env.SchemaVersion, payload).ToData());
                    }
                    else
                    {
                        Problems.Add(new MigrationProblem(RemapError.ComponentNotRemappable, path, env.TypeId));
                        items.Add(item);
                    }
                }
                return DataValue.Array(items);
            }

            private DataValue IdArray(DataValue list)
            {
                if (list.Kind != DataKind.Array) return list;
                var items = new List<DataValue>(list.Items.Count);
                foreach (var item in list.Items) items.Add(item.Kind == DataKind.String ? DataValue.Of(Map(item.String)) : item);
                return DataValue.Array(items);
            }

            private DataValue Ids(DataValue obj, params string[] keys)
            {
                if (obj == null || obj.Kind != DataKind.Object) return obj;
                var r = obj;
                foreach (var k in keys)
                {
                    var v = r.Get(k);
                    if (v != null && v.Kind == DataKind.String) r = r.With(k, DataValue.Of(Map(v.String)));
                }
                return r;
            }

            private static DataValue Sub(DataValue obj, string key, Func<DataValue, DataValue> f)
            {
                if (obj == null || obj.Kind != DataKind.Object) return obj;
                var v = obj.Get(key);
                return v == null || v.Kind == DataKind.Null ? obj : obj.With(key, f(v));
            }

            private static DataValue Each(DataValue obj, string key, Func<DataValue, DataValue> f) =>
                Sub(obj, key, list =>
                {
                    if (list.Kind != DataKind.Array) return list;
                    var items = new List<DataValue>(list.Items.Count);
                    foreach (var item in list.Items) items.Add(f(item));
                    return DataValue.Array(items);
                });

            // ---------------------------------------------------------------- leftovers

            /// <summary>Any ID-shaped string the typed pass did not write is unsafe: it may be an un-remapped reference.</summary>
            public void ScanLeftovers(DataValue v, string path)
            {
                switch (v.Kind)
                {
                    case DataKind.String:
                        if (UuidShape.IsMatch(v.String) && !_produced.Contains(v.String))
                            Problems.Add(new MigrationProblem(RemapError.UnmappedId, path.Length == 0 ? "$" : path));
                        break;
                    case DataKind.Array:
                        for (int i = 0; i < v.Items.Count; i++) ScanLeftovers(v.Items[i], path + "[" + i + "]");
                        break;
                    case DataKind.Object:
                        foreach (var m in v.Members)
                        {
                            if (UuidShape.IsMatch(m.Key)) Problems.Add(new MigrationProblem(RemapError.UnmappedId, path + "{key}"));
                            ScanLeftovers(m.Value, path.Length == 0 ? m.Key : path + "." + m.Key);
                        }
                        break;
                }
            }

            private static bool ContainsIdShape(DataValue v)
            {
                switch (v.Kind)
                {
                    case DataKind.String: return UuidShape.IsMatch(v.String);
                    case DataKind.Array:
                        foreach (var i in v.Items)
                            if (ContainsIdShape(i)) return true;
                        return false;
                    case DataKind.Object:
                        foreach (var m in v.Members)
                            if (UuidShape.IsMatch(m.Key) || ContainsIdShape(m.Value)) return true;
                        return false;
                    default: return false;
                }
            }
        }
    }
}
