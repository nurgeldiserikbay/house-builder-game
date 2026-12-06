using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>
    /// Applies a change set to a snapshot's data, producing a staged copy. Every change's "before" must equal the
    /// current record exactly (HIST-T02: stale before rejects the whole set). Only reversible collections the
    /// registry knows are accepted; today that is the world entity collection.
    /// </summary>
    public static class ChangeApplier
    {
        public static DataValue Apply(ProjectState state, ChangeSet changes, out Diagnostic error)
        {
            error = null;
            var byScope = new Dictionary<EntityId, List<RecordChange>>();
            foreach (var c in changes.Changes)
            {
                if (c.CollectionId != ChangeSet.EntitiesCollection)
                {
                    error = new Diagnostic(CommandError.ValidationFailed, new[] { c.RecordId }, "unknown_collection:" + c.CollectionId);
                    return null;
                }
                if (c.After != null && c.After.Get("entityId")?.String != c.RecordId.ToString())
                {
                    error = new Diagnostic(CommandError.ValidationFailed, new[] { c.RecordId }, "record_id_mismatch");
                    return null;
                }
                if (!byScope.TryGetValue(c.ScopeId, out var list)) byScope.Add(c.ScopeId, list = new List<RecordChange>());
                list.Add(c);
            }

            DataValue root = state.Data;
            foreach (var pair in byScope)
            {
                if (pair.Key == state.Scene.ScopeId)
                {
                    var scene = ApplyToScene(state.Scene, pair.Value, out error);
                    if (scene == null) return null;
                    root = root.With("scene", scene);
                    continue;
                }
                int index = -1;
                for (int i = 0; i < state.Orders.Count; i++)
                    if (state.Orders[i].Scene.ScopeId == pair.Key) index = i;
                if (index < 0)
                {
                    error = new Diagnostic(CommandError.ValidationFailed, null, "unknown_scope:" + pair.Key);
                    return null;
                }
                var orderScene = ApplyToScene(state.Orders[index].Scene, pair.Value, out error);
                if (orderScene == null) return null;
                var orders = new List<DataValue>(root.Get("orders").Items);
                orders[index] = orders[index].With("scene", orderScene);
                root = root.With("orders", DataValue.Array(orders));
            }
            return root;
        }

        private static DataValue ApplyToScene(Scene scene, List<RecordChange> changes, out Diagnostic error)
        {
            error = null;
            var records = new Dictionary<string, DataValue>(StringComparer.Ordinal);
            foreach (var e in scene.Entities) records[e.Id.ToString()] = e.Data;
            foreach (var c in changes)
            {
                string id = c.RecordId.ToString();
                records.TryGetValue(id, out var current);
                bool matches = c.Before == null ? current == null
                    : current != null && CanonicalJson.Write(current) == CanonicalJson.Write(c.Before);
                if (!matches)
                {
                    error = new Diagnostic(CommandError.ValidationFailed, new[] { c.RecordId }, "stale_before");
                    return null;
                }
                if (c.After == null) records.Remove(id);
                else records[id] = c.After;
            }
            var ids = new List<string>(records.Keys);
            ids.Sort(StringComparer.Ordinal);
            var list = new List<DataValue>(ids.Count);
            foreach (var id in ids) list.Add(records[id]);
            return scene.Data.With("entities", DataValue.Array(list));
        }
    }
}
