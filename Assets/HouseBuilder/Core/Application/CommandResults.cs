using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>Stable command error codes (CORE_INTERFACES "Ошибки").</summary>
    public static class CommandError
    {
        public const string ValidationFailed = "VALIDATION_FAILED";
        public const string RevisionConflict = "REVISION_CONFLICT";
        public const string CommandExpired = "COMMAND_EXPIRED";
        public const string CommandIdConflict = "COMMAND_ID_CONFLICT";
        public const string DependencyUnresolved = "DEPENDENCY_UNRESOLVED";
        public const string StorageFailed = "STORAGE_FAILED";
        public const string CommitOutcomeUnknown = "COMMIT_OUTCOME_UNKNOWN";
    }

    /// <summary>A rule/planner finding: code + affected IDs + machine detail; UI never parses free text.</summary>
    public sealed class Diagnostic
    {
        public Diagnostic(string code, IReadOnlyList<EntityId> entityIds = null, string detail = null)
        {
            Code = code;
            EntityIds = entityIds ?? new EntityId[0];
            Detail = detail;
        }

        public string Code { get; }
        public IReadOnlyList<EntityId> EntityIds { get; }
        public string Detail { get; }
        public override string ToString() => Code + (Detail == null ? "" : " (" + Detail + ")");
    }

    /// <summary>Planner output: proposed changes or errors. Planners never write state.</summary>
    public sealed class PlanResult
    {
        private PlanResult(IReadOnlyList<RecordChange> changes, IReadOnlyList<Diagnostic> errors)
        {
            Changes = changes;
            Errors = errors;
        }

        public IReadOnlyList<RecordChange> Changes { get; }
        public IReadOnlyList<Diagnostic> Errors { get; }
        public bool IsOk => Errors.Count == 0;

        public static PlanResult Ok(IReadOnlyList<RecordChange> changes) => new PlanResult(changes, new Diagnostic[0]);
        public static PlanResult Fail(params Diagnostic[] errors) => new PlanResult(new RecordChange[0], errors);
        public static PlanResult Fail(string code, string detail = null, params EntityId[] ids) => Fail(new Diagnostic(code, ids, detail));
    }

    /// <summary>
    /// Local consistency token binding a preview to command digest, revision and plan digest. Not a secret.
    /// </summary>
    public sealed class PreviewToken
    {
        public PreviewToken(string commandDigest, ulong revision, string planDigest)
        {
            CommandDigest = commandDigest;
            Revision = revision;
            PlanDigest = planDigest;
        }

        public string CommandDigest { get; }
        public ulong Revision { get; }
        public string PlanDigest { get; }
    }

    public sealed class PreviewResult
    {
        public PreviewResult(ChangeSet changes, IReadOnlyList<Diagnostic> errors, ulong revision, PreviewToken token)
        {
            Changes = changes;
            Errors = errors;
            Revision = revision;
            Token = token;
        }

        public ChangeSet Changes { get; }
        public IReadOnlyList<Diagnostic> Errors { get; }
        public ulong Revision { get; }

        /// <summary>Null when the preview has errors: such a plan cannot be committed.</summary>
        public PreviewToken Token { get; }

        public bool IsOk => Errors.Count == 0;
    }

    public enum CommitStatus
    {
        Committed,
        AlreadyCommitted,
        NoChanges,
        Rejected,
        Conflict,
        OutcomeUnknown,
    }

    /// <summary>Durable receipt as stored in appliedCommands.</summary>
    public sealed class CommitReceipt
    {
        public CommitReceipt(EntityId projectId, EntityId commandId, EntityId actorId, string commandDigest, ulong committedRevision, DataValue result)
        {
            ProjectId = projectId;
            CommandId = commandId;
            ActorId = actorId;
            CommandDigest = commandDigest;
            CommittedRevision = committedRevision;
            Result = result;
        }

        public EntityId ProjectId { get; }
        public EntityId CommandId { get; }
        public EntityId ActorId { get; }
        public string CommandDigest { get; }
        public ulong CommittedRevision { get; }
        public DataValue Result { get; }
    }

    public sealed class CommitResult
    {
        private CommitResult(CommitStatus status, CommitReceipt receipt, IReadOnlyList<Diagnostic> diagnostics)
        {
            Status = status;
            Receipt = receipt;
            Diagnostics = diagnostics;
        }

        public CommitStatus Status { get; }
        public CommitReceipt Receipt { get; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; }
        public string Code => Diagnostics.Count > 0 ? Diagnostics[0].Code : null;

        public static CommitResult Committed(CommitReceipt r) => new CommitResult(CommitStatus.Committed, r, new Diagnostic[0]);
        public static CommitResult Already(CommitReceipt r) => new CommitResult(CommitStatus.AlreadyCommitted, r, new Diagnostic[0]);
        public static CommitResult NoChanges() => new CommitResult(CommitStatus.NoChanges, null, new Diagnostic[0]);
        public static CommitResult Rejected(IReadOnlyList<Diagnostic> d) => new CommitResult(CommitStatus.Rejected, null, d);
        public static CommitResult Rejected(string code, string detail = null) => Rejected(new[] { new Diagnostic(code, null, detail) });
        public static CommitResult Conflict(string code, string detail = null) =>
            new CommitResult(CommitStatus.Conflict, null, new[] { new Diagnostic(code, null, detail) });
        public static CommitResult Unknown() =>
            new CommitResult(CommitStatus.OutcomeUnknown, null, new[] { new Diagnostic(CommandError.CommitOutcomeUnknown) });
    }
}
