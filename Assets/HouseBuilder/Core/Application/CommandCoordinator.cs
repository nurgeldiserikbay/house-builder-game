using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>
    /// Single writer of one project root (TX-09). Preview plans on the current immutable snapshot without side effects;
    /// Commit re-checks dedup, revision and the preview token, re-plans, validates the staged snapshot, writes it through
    /// <see cref="IProjectCommitStore"/> and only then publishes it. History (undo/redo), the dedup receipt and the
    /// revision bump are part of the same staged snapshot, so they are durable together with the world change.
    /// Not thread-safe: one coordinator per project, called from one thread.
    /// </summary>
    public sealed class CommandCoordinator
    {
        public const string UndoType = "game.history.undo";
        public const string RedoType = "game.history.redo";
        public const string BatchType = "game.core.batch";
        public const int MaxHistory = 1000;
        public const int MaxBatchItems = 128;

        private readonly Dictionary<string, ICommandPlanner> _planners = new Dictionary<string, ICommandPlanner>(StringComparer.Ordinal);
        private readonly IReadOnlyList<IProjectRule> _rules;
        private readonly IProjectCommitStore _store;
        private readonly int _receiptRetention;

        public CommandCoordinator(ProjectState current, IEnumerable<ICommandPlanner> planners, IEnumerable<IProjectRule> rules,
            IProjectCommitStore store, int receiptRetention = 10000)
        {
            Current = current ?? throw new ArgumentNullException(nameof(current));
            foreach (var p in planners)
            {
                if (p.TypeId == UndoType || p.TypeId == RedoType || p.TypeId == BatchType || _planners.ContainsKey(p.TypeId))
                    throw new ArgumentException("duplicate or reserved command type " + p.TypeId);
                _planners.Add(p.TypeId, p);
            }
            _rules = new List<IProjectRule>(rules);
            _store = store ?? throw new ArgumentNullException(nameof(store));
            if (receiptRetention < 1) throw new ArgumentOutOfRangeException(nameof(receiptRetention));
            _receiptRetention = receiptRetention;
        }

        /// <summary>Last durable snapshot. Projections read this; it changes only after a durable commit.</summary>
        public ProjectState Current { get; private set; }

        /// <summary>True after an unknown storage outcome until <see cref="Recover"/> (TX-T13).</summary>
        public bool WriterBlocked { get; private set; }

        /// <summary>Raised after a durable commit with the new snapshot. Subscriber exceptions do not undo the commit.</summary>
        public event Action<ProjectState, CommitReceipt> Committed;

        // ------------------------------------------------------------------ preview

        public PreviewResult Preview(CommandEnvelope command)
        {
            var state = Current;
            var errors = new List<Diagnostic>();
            if (command.ExpectedRevision != state.Revision)
                errors.Add(new Diagnostic(CommandError.RevisionConflict));
            if (errors.Count == 0)
            {
                var staged = Stage(command, state, out var changes, out var diagnostics);
                if (staged == null) return new PreviewResult(changes ?? ChangeSet.Empty, diagnostics, state.Revision, null);
                return new PreviewResult(changes, diagnostics, state.Revision,
                    new PreviewToken(command.Digest, state.Revision, changes.Digest()));
            }
            return new PreviewResult(ChangeSet.Empty, errors, state.Revision, null);
        }

        // ------------------------------------------------------------------ commit

        public CommitResult Commit(CommandEnvelope command, PreviewToken token)
        {
            if (WriterBlocked) return CommitResult.Rejected(CommandError.CommitOutcomeUnknown, "writer_blocked_until_recovery");
            var state = Current;

            // 2. Dedup before revision checks: a known ID returns its stored receipt even at a later revision.
            var known = FindReceipt(state, command.CommandId);
            if (known != null)
            {
                if (known.CommandDigest == command.Digest && known.ActorId == command.ActorId && known.ProjectId == state.WorldId)
                    return CommitResult.Already(known);
                return CommitResult.Conflict(CommandError.CommandIdConflict);
            }

            // 3. Unknown ID: floor <= issued <= expected == current.
            if (command.IssuedRevision < state.DedupFloorRevision) return CommitResult.Rejected(CommandError.CommandExpired);
            if (command.IssuedRevision > command.ExpectedRevision) return CommitResult.Rejected(CommandError.ValidationFailed, "issued_after_expected");
            if (command.ExpectedRevision != state.Revision) return CommitResult.Conflict(CommandError.RevisionConflict);

            // 4-6. Re-plan on the current snapshot, validate the staged snapshot, compare with the preview.
            // Planning errors are reported as such even without a token, so the caller sees the real reason.
            var staged = Stage(command, state, out var changes, out var diagnostics);
            if (staged == null) return CommitResult.Rejected(diagnostics);
            if (token == null || token.CommandDigest != command.Digest || token.Revision != state.Revision)
                return CommitResult.Rejected(CommandError.ValidationFailed, "preview_token_mismatch");
            if (changes.Digest() != token.PlanDigest) return CommitResult.Rejected(CommandError.ValidationFailed, "preview_changed");
            if (changes.IsEmpty) return CommitResult.NoChanges();

            // 7. Durable commit.
            var outcome = _store.Commit(staged, state.Revision);
            if (outcome == StoreOutcome.DefiniteFailure) return CommitResult.Rejected(CommandError.StorageFailed);
            if (outcome == StoreOutcome.Unknown)
            {
                WriterBlocked = true;
                return CommitResult.Unknown();
            }

            // 8. Publish only after durability.
            Current = staged;
            var receipt = FindReceipt(staged, command.CommandId);
            try
            {
                Committed?.Invoke(staged, receipt);
            }
            catch (Exception)
            {
                // TX-09 step 8: a failing subscriber never undoes a durable commit; projections rebuild from the snapshot.
            }
            return CommitResult.Committed(receipt);
        }

        /// <summary>
        /// After an unknown outcome the caller reloads the last committed snapshot (save recovery) and hands it back.
        /// Commands are then retried with their original IDs: if the write did land, dedup returns its receipt.
        /// </summary>
        public void Recover(ProjectState recovered)
        {
            Current = recovered ?? throw new ArgumentNullException(nameof(recovered));
            WriterBlocked = false;
        }

        // ------------------------------------------------------------------ planning

        /// <summary>Plans, applies and validates. Returns the staged snapshot, or null with diagnostics.</summary>
        private ProjectState Stage(CommandEnvelope command, ProjectState state, out ChangeSet changes, out List<Diagnostic> diagnostics)
        {
            diagnostics = new List<Diagnostic>();
            changes = null;
            var historyOp = HistoryOp.Record;
            DataValue entry = null;

            if (command.TypeId == UndoType || command.TypeId == RedoType)
            {
                bool undo = command.TypeId == UndoType;
                var stack = state.Data.Get(undo ? "undoHistory" : "redoHistory").Items;
                var requested = command.Payload.Get("historyEntryId")?.String;
                if (stack.Count == 0 || stack[stack.Count - 1].Get("historyEntryId")?.String != requested)
                {
                    diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, "history_entry_not_on_top"));
                    return null;
                }
                entry = stack[stack.Count - 1];
                var recorded = ReadChangeSet(entry);
                if (recorded == null)
                {
                    diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, "history_entry_unreadable"));
                    return null;
                }
                changes = undo ? recorded.Inverse() : recorded;
                historyOp = undo ? HistoryOp.Undo : HistoryOp.Redo;
            }
            else
            {
                changes = PlanCommand(command, state, diagnostics);
                if (changes == null) return null;
            }

            if (changes.IsEmpty) return state; // NO_CHANGES: nothing staged, redo kept (TX-T12)

            var data = ChangeApplier.Apply(state, changes, out var applyError);
            if (data == null)
            {
                diagnostics.Add(applyError);
                return null;
            }
            data = WithBookkeeping(data, state, command, changes, historyOp, entry);
            var decoded = ProjectStateCodec.Decode(data);
            if (!decoded.IsOk)
            {
                diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, decoded.Error.ToString()));
                return null;
            }
            var staged = decoded.Value;
            foreach (var v in WorldInvariants.Check(staged))
                diagnostics.Add(new Diagnostic(v.Code, new[] { v.EntityId }, v.Detail));
            foreach (var rule in _rules) diagnostics.AddRange(rule.Validate(staged, changes));
            return diagnostics.Count == 0 ? staged : null;
        }

        private ChangeSet PlanCommand(CommandEnvelope command, ProjectState state, List<Diagnostic> diagnostics)
        {
            var collected = new List<RecordChange>();
            if (command.TypeId == BatchType)
            {
                var items = command.Payload.Get("items");
                if (command.PayloadVersion != 1 || items == null || items.Kind != DataKind.Array || items.Items.Count == 0 || items.Items.Count > MaxBatchItems)
                {
                    diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, "batch_items"));
                    return null;
                }
                // Children plan sequentially on a staging state; intermediate states are never published (TX-10).
                var staging = state;
                var merged = new Dictionary<string, RecordChange>(StringComparer.Ordinal);
                var order = new List<string>();
                for (int i = 0; i < items.Items.Count; i++)
                {
                    var item = items.Items[i];
                    var type = item.Get("typeId")?.String;
                    var payload = item.Get("payload");
                    var version = item.Get("payloadVersion");
                    if (type == null || payload == null || payload.Kind != DataKind.Object || version == null || version.Kind != DataKind.Integer ||
                        type == BatchType || type == UndoType || type == RedoType)
                    {
                        diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, "batch_item_" + i + (type == BatchType ? "_nested_batch" : "")));
                        return null;
                    }
                    var child = CommandEnvelope.Create(command.CommandId, command.ActorId, type, command.ExpectedRevision,
                        command.IssuedRevision, payload, version.Integer);
                    var childChanges = PlanSingle(child, staging, new PlanningContext(command.CommandId, "b" + i + "/"), diagnostics);
                    if (childChanges == null) return null;
                    if (childChanges.IsEmpty) continue;
                    var data = ChangeApplier.Apply(staging, childChanges, out var err);
                    if (data == null) { diagnostics.Add(err); return null; }
                    var decoded = ProjectStateCodec.Decode(data);
                    if (!decoded.IsOk) { diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, decoded.Error.ToString())); return null; }
                    staging = decoded.Value;
                    foreach (var c in childChanges.Changes)
                    {
                        // Net effect per record: first "before", last "after".
                        if (merged.TryGetValue(c.Key, out var prev))
                        {
                            if (prev.Before == null && c.After == null) { merged.Remove(c.Key); order.Remove(c.Key); continue; }
                            merged[c.Key] = new RecordChange(c.ScopeId, c.OwnerModuleId, c.CollectionId, c.RecordId, prev.Before, c.After);
                        }
                        else
                        {
                            merged.Add(c.Key, c);
                            order.Add(c.Key);
                        }
                    }
                }
                foreach (var k in order) collected.Add(merged[k]);
            }
            else
            {
                var single = PlanSingle(command, state, new PlanningContext(command.CommandId), diagnostics);
                if (single == null) return null;
                collected.AddRange(single.Changes);
            }
            var normalized = ChangeSet.Normalize(collected, out var normError);
            if (normalized == null) diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, normError));
            return normalized;
        }

        private ChangeSet PlanSingle(CommandEnvelope command, ProjectState state, PlanningContext context, List<Diagnostic> diagnostics)
        {
            if (!_planners.TryGetValue(command.TypeId, out var planner))
            {
                diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, "unknown_command_type:" + command.TypeId));
                return null;
            }
            var plan = planner.Plan(command, state, context);
            if (!plan.IsOk)
            {
                diagnostics.AddRange(plan.Errors);
                return null;
            }
            foreach (var c in plan.Changes)
            {
                // MOD-11/MOD-T12: a planner writes only records of its own module.
                if (c.OwnerModuleId != planner.OwnerModuleId)
                {
                    diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, new[] { c.RecordId }, "foreign_owner_module:" + c.OwnerModuleId));
                    return null;
                }
            }
            var set = ChangeSet.Normalize(plan.Changes, out var error);
            if (set == null) diagnostics.Add(new Diagnostic(CommandError.ValidationFailed, null, error));
            return set;
        }

        // ------------------------------------------------------------------ bookkeeping

        private enum HistoryOp { Record, Undo, Redo }

        private DataValue WithBookkeeping(DataValue data, ProjectState state, CommandEnvelope command, ChangeSet changes,
            HistoryOp op, DataValue movedEntry)
        {
            ulong revision = checked(state.Revision + 1);
            var undo = new List<DataValue>(state.Data.Get("undoHistory").Items);
            var redo = new List<DataValue>(state.Data.Get("redoHistory").Items);
            switch (op)
            {
                case HistoryOp.Record:
                    undo.Add(HistoryEntry(command, state.Revision, revision, changes));
                    redo.Clear(); // a new ordinary operation clears redo
                    break;
                case HistoryOp.Undo:
                    undo.RemoveAt(undo.Count - 1);
                    redo.Add(movedEntry);
                    break;
                case HistoryOp.Redo:
                    redo.RemoveAt(redo.Count - 1);
                    undo.Add(movedEntry);
                    break;
            }
            while (undo.Count > MaxHistory) undo.RemoveAt(0);

            var receipts = new List<DataValue>(state.Data.Get("appliedCommands").Items);
            receipts.Add(DataValue.Object(new[]
            {
                CommandEnvelope.Member("commandId", DataValue.Of(command.CommandId.ToString())),
                CommandEnvelope.Member("payloadHash", DataValue.Of(command.Digest)),
                CommandEnvelope.Member("revision", DataValue.Of(DecimalText.Format(revision))),
                CommandEnvelope.Member("result", DataValue.Object(new[]
                {
                    CommandEnvelope.Member("status", DataValue.Of("committed")),
                    CommandEnvelope.Member("changeCount", DataValue.Of((long)changes.Changes.Count)),
                })),
                CommandEnvelope.Member("actorId", DataValue.Of(command.ActorId.ToString())),
                CommandEnvelope.Member("projectId", DataValue.Of(state.WorldId.ToString())),
            }));
            ulong floor = state.DedupFloorRevision;
            while (receipts.Count > _receiptRetention)
            {
                // Compaction (WM-06): the floor rises past every dropped receipt, so a retry of a dropped ID is
                // COMMAND_EXPIRED instead of executing twice.
                DecimalText.TryParseUInt64(receipts[0].Get("revision").String, out var dropped);
                if (dropped > floor) floor = dropped;
                receipts.RemoveAt(0);
            }

            return data
                .With("revision", DataValue.Of(DecimalText.Format(revision)))
                .With("dedupFloorRevision", DataValue.Of(DecimalText.Format(floor)))
                .With("appliedCommands", DataValue.Array(receipts))
                .With("undoHistory", DataValue.Array(undo))
                .With("redoHistory", DataValue.Array(redo));
        }

        private static DataValue HistoryEntry(CommandEnvelope command, ulong baseRevision, ulong committedRevision, ChangeSet changes)
        {
            var ctx = new PlanningContext(command.CommandId);
            return DataValue.Object(new[]
            {
                CommandEnvelope.Member("historyEntryId", DataValue.Of(ctx.NewId("history").ToString())),
                CommandEnvelope.Member("originalCommandId", DataValue.Of(command.CommandId.ToString())),
                CommandEnvelope.Member("committedRevision", DataValue.Of(DecimalText.Format(committedRevision))),
                CommandEnvelope.Member("changeSet", DataValue.Object(new[]
                {
                    CommandEnvelope.Member("changeSetId", DataValue.Of(ctx.NewId("changeset").ToString())),
                    CommandEnvelope.Member("commandId", DataValue.Of(command.CommandId.ToString())),
                    CommandEnvelope.Member("baseRevision", DataValue.Of(DecimalText.Format(baseRevision))),
                    CommandEnvelope.Member("changes", changes.ChangesToData()),
                })),
            });
        }

        private static ChangeSet ReadChangeSet(DataValue entry)
        {
            var items = entry.Get("changeSet")?.Get("changes");
            if (items == null || items.Kind != DataKind.Array) return null;
            var list = new List<RecordChange>();
            foreach (var item in items.Items)
            {
                var c = RecordChange.FromData(item);
                if (c == null) return null;
                list.Add(c);
            }
            return ChangeSet.Normalize(list, out _);
        }

        private static CommitReceipt FindReceipt(ProjectState state, EntityId commandId)
        {
            string id = commandId.ToString();
            foreach (var r in state.Data.Get("appliedCommands").Items)
            {
                if (r.Get("commandId")?.String != id) continue;
                DecimalText.TryParseUInt64(r.Get("revision")?.String, out var rev);
                EntityId.TryParse(r.Get("actorId")?.String, out var actor);
                EntityId.TryParse(r.Get("projectId")?.String, out var project);
                return new CommitReceipt(project, commandId, actor, r.Get("payloadHash")?.String, rev, r.Get("result"));
            }
            return null;
        }
    }
}
