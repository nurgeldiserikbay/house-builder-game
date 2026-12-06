using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>
    /// Plans one command type (CORE_INTERFACES ICommandPlanner). Must be deterministic: no clock, randomness, network
    /// or UI; new IDs come from <see cref="DeterministicIds"/> with the command ID. Never mutates the snapshot.
    /// </summary>
    public interface ICommandPlanner
    {
        string TypeId { get; }

        /// <summary>Module that owns the records this planner writes (MOD-11 ownership check).</summary>
        string OwnerModuleId { get; }

        PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context);
    }

    /// <summary>Per-plan context: deterministic ID allocation unique within the command, including batch children.</summary>
    public sealed class PlanningContext
    {
        private readonly string _prefix;

        public PlanningContext(EntityId commandId, string allocationPrefix = "")
        {
            CommandId = commandId;
            _prefix = allocationPrefix ?? "";
        }

        public EntityId CommandId { get; }

        /// <summary>ID for a new record: same command + same key always gives the same ID (WM-T11).</summary>
        public EntityId NewId(string allocationKey) => DeterministicIds.Derive(CommandId, _prefix + allocationKey);
    }

    /// <summary>Validates a proposed snapshot (CORE_INTERFACES IProjectRule). Returns errors; empty = valid.</summary>
    public interface IProjectRule
    {
        System.Collections.Generic.IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes);
    }

    public enum StoreOutcome
    {
        /// <summary>The snapshot is durable.</summary>
        Durable,

        /// <summary>Proven not written; the previous snapshot is still the committed one.</summary>
        DefiniteFailure,

        /// <summary>Cannot tell (e.g. crash or I/O error after the write started). Recovery must decide.</summary>
        Unknown,
    }

    /// <summary>Durable commit port (CORE_INTERFACES IProjectStore); Infrastructure implements it (IMP-12).</summary>
    public interface IProjectCommitStore
    {
        StoreOutcome Commit(ProjectState proposed, ulong expectedRevision);
    }
}
