using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>One record change of change-set.v1: null before = create, null after = delete.</summary>
    public sealed class RecordChange
    {
        public RecordChange(EntityId scopeId, string ownerModuleId, string collectionId, EntityId recordId, DataValue before, DataValue after)
        {
            if (before == null && after == null) throw new ArgumentException("before and after are both null");
            ScopeId = scopeId;
            OwnerModuleId = ownerModuleId;
            CollectionId = collectionId;
            RecordId = recordId;
            Before = before;
            After = after;
        }

        public EntityId ScopeId { get; }
        public string OwnerModuleId { get; }
        public string CollectionId { get; }
        public EntityId RecordId { get; }
        public DataValue Before { get; }
        public DataValue After { get; }

        public bool IsNoOp => Before != null && After != null && CanonicalJson.Write(Before) == CanonicalJson.Write(After);

        public RecordChange Inverse() => new RecordChange(ScopeId, OwnerModuleId, CollectionId, RecordId, After, Before);

        internal string Key => ScopeId + "|" + CollectionId + "|" + RecordId;

        public DataValue ToData() => DataValue.Object(new[]
        {
            CommandEnvelope.Member("scopeId", DataValue.Of(ScopeId.ToString())),
            CommandEnvelope.Member("ownerModuleId", DataValue.Of(OwnerModuleId)),
            CommandEnvelope.Member("collectionId", DataValue.Of(CollectionId)),
            CommandEnvelope.Member("recordId", DataValue.Of(RecordId.ToString())),
            CommandEnvelope.Member("before", Before ?? DataValue.Null),
            CommandEnvelope.Member("after", After ?? DataValue.Null),
        });

        public static RecordChange FromData(DataValue d)
        {
            if (d == null || d.Kind != DataKind.Object) return null;
            var scope = d.Get("scopeId");
            var owner = d.Get("ownerModuleId");
            var coll = d.Get("collectionId");
            var rec = d.Get("recordId");
            var before = d.Get("before");
            var after = d.Get("after");
            if (scope?.Kind != DataKind.String || owner?.Kind != DataKind.String || coll?.Kind != DataKind.String ||
                rec?.Kind != DataKind.String || before == null || after == null) return null;
            if (!EntityId.TryParse(scope.String, out var scopeId) || !EntityId.TryParse(rec.String, out var recordId)) return null;
            DataValue b = before.Kind == DataKind.Null ? null : before;
            DataValue a = after.Kind == DataKind.Null ? null : after;
            if ((b != null && b.Kind != DataKind.Object) || (a != null && a.Kind != DataKind.Object) || (a == null && b == null)) return null;
            return new RecordChange(scopeId, owner.String, coll.String, recordId, b, a);
        }
    }

    /// <summary>
    /// Normalised, ordered change set (HISTORY_AND_MIGRATIONS "ChangeSet"): one change per composite key, no-ops
    /// dropped, sorted by (scope, collection, record) so its digest does not depend on planner iteration order.
    /// </summary>
    public sealed class ChangeSet
    {
        public const string EntitiesCollection = "game.world.entities";

        private ChangeSet(IReadOnlyList<RecordChange> changes) { Changes = changes; }

        public IReadOnlyList<RecordChange> Changes { get; }
        public bool IsEmpty => Changes.Count == 0;

        public static readonly ChangeSet Empty = new ChangeSet(new RecordChange[0]);

        /// <summary>Normalises; returns null and a reason when two changes share a key (HIST-T01).</summary>
        public static ChangeSet Normalize(IEnumerable<RecordChange> changes, out string error)
        {
            error = null;
            var list = new List<RecordChange>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in changes)
            {
                if (!keys.Add(c.Key)) { error = "DUPLICATE_RECORD_KEY " + c.RecordId; return null; }
                if (!c.IsNoOp) list.Add(c);
            }
            list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return new ChangeSet(list);
        }

        public ChangeSet Inverse()
        {
            var inv = new List<RecordChange>(Changes.Count);
            foreach (var c in Changes) inv.Add(c.Inverse());
            return new ChangeSet(inv);
        }

        public DataValue ChangesToData()
        {
            var items = new List<DataValue>(Changes.Count);
            foreach (var c in Changes) items.Add(c.ToData());
            return DataValue.Array(items);
        }

        public string Digest() => CanonicalJson.Sha256Hex(ChangesToData());
    }
}
