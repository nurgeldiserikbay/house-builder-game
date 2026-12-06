using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>A module that contributes command planners and project rules (MOD-04 Register, CORE_INTERFACES).</summary>
    public interface ICommandModule : IGameModule
    {
        IReadOnlyList<ICommandPlanner> Planners { get; }
        IReadOnlyList<IProjectRule> Rules { get; }
    }

    public static class CompositionError
    {
        public const string PlannerNotDeclared = "PLANNER_NOT_DECLARED";
        public const string PlannerMissing = "PLANNER_MISSING";
        public const string ReservedCommandType = "RESERVED_COMMAND_TYPE";
        public const string InvalidRule = "INVALID_RULE";
    }

    public static class ComponentRuleError
    {
        /// <summary>The entity carries a component no active module understands; it can be seen but not changed (MOD-08).</summary>
        public const string EntityLocked = "ENTITY_LOCKED";

        /// <summary>A written component is unknown, not at its current version, duplicated or fails its codec validation.</summary>
        public const string ComponentInvalid = "COMPONENT_INVALID";
    }

    /// <summary>
    /// Core rule that keeps component data honest on every commit: an entity with an unknown or newer component is
    /// never modified or removed (its data must survive until the module is back), and any component a command writes
    /// must belong to a registered module, be at that module's current version and pass its validation.
    /// </summary>
    public sealed class ComponentCompatibilityRule : IProjectRule
    {
        private readonly ModuleRegistry _registry;

        public ComponentCompatibilityRule(ModuleRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            var result = new List<Diagnostic>();
            foreach (var c in changes.Changes)
            {
                if (c.CollectionId != ChangeSet.EntitiesCollection) continue;
                var before = Present(c.Before);
                var after = Present(c.After);
                if (before != null && !ProjectMigration.IsEditable(before, _registry))
                {
                    result.Add(new Diagnostic(ComponentRuleError.EntityLocked, new[] { c.RecordId }));
                    continue;
                }
                if (after == null) continue;
                string problem = CheckWritten(after.Get("components"));
                if (problem != null) result.Add(new Diagnostic(ComponentRuleError.ComponentInvalid, new[] { c.RecordId }, problem));
            }
            return result;
        }

        private string CheckWritten(DataValue comps)
        {
            if (comps == null) return null;
            if (comps.Kind != DataKind.Array) return "components_not_array";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in comps.Items)
            {
                var env = ComponentEnvelope.FromData(item);
                if (env == null) return "malformed_envelope";
                if (!seen.Add(env.TypeId)) return "duplicate:" + env.TypeId;
                if (!_registry.Codecs.TryGetValue(env.TypeId, out var codec)) return "unknown_type:" + env.TypeId;
                if (env.SchemaVersion != codec.CurrentVersion) return "not_current:" + env.TypeId;
                string err = codec.Validate(env.Payload);
                if (err != null) return err + ":" + env.TypeId;
            }
            return null;
        }

        private static DataValue Present(DataValue v) => v == null || v.Kind == DataKind.Null ? null : v;
    }

    /// <summary>
    /// Composition root for the command side (MOD-03 Register -> FreezeRegistry): builds the immutable registry, then
    /// collects planners and rules from modules in activation order. Every planner must serve a command type its own
    /// manifest declares, and every declared command type must have exactly one planner (MOD-11 ownership). Any
    /// problem returns no composition, so a half-registered module never runs.
    /// </summary>
    public sealed class ModuleComposition
    {
        private ModuleComposition(ModuleRegistry registry, IReadOnlyList<ICommandPlanner> planners, IReadOnlyList<IProjectRule> rules)
        {
            Registry = registry;
            Planners = planners;
            Rules = rules;
        }

        public ModuleRegistry Registry { get; }
        public IReadOnlyList<ICommandPlanner> Planners { get; }

        /// <summary><see cref="ComponentCompatibilityRule"/> first, then module rules in activation order.</summary>
        public IReadOnlyList<IProjectRule> Rules { get; }

        public static ModuleComposition Build(IReadOnlyList<IGameModule> modules, ModuleVersion coreApi, out List<RegistryDiagnostic> diagnostics)
        {
            var registry = ModuleRegistryBuilder.Build(modules, coreApi, out diagnostics);
            if (registry == null) return null;

            var planners = new List<ICommandPlanner>();
            var byType = new Dictionary<string, ICommandPlanner>(StringComparer.Ordinal);
            var rules = new List<IProjectRule> { new ComponentCompatibilityRule(registry) };
            foreach (var module in registry.ActivationOrder)
            {
                if (!(module is ICommandModule cm)) continue;
                string moduleId = module.Manifest.ModuleId;
                foreach (var p in cm.Planners ?? new ICommandPlanner[0])
                {
                    if (p == null)
                    {
                        diagnostics.Add(new RegistryDiagnostic(CompositionError.PlannerNotDeclared, moduleId));
                        continue;
                    }
                    if (p.TypeId == CommandCoordinator.UndoType || p.TypeId == CommandCoordinator.RedoType || p.TypeId == CommandCoordinator.BatchType)
                    {
                        diagnostics.Add(new RegistryDiagnostic(CompositionError.ReservedCommandType, p.TypeId));
                        continue;
                    }
                    if (!registry.CommandOwners.TryGetValue(p.TypeId, out var owner) || owner != moduleId || p.OwnerModuleId != moduleId)
                    {
                        diagnostics.Add(new RegistryDiagnostic(CompositionError.PlannerNotDeclared, p.TypeId));
                        continue;
                    }
                    if (byType.ContainsKey(p.TypeId))
                    {
                        diagnostics.Add(new RegistryDiagnostic(RegistryError.DuplicateType, p.TypeId));
                        continue;
                    }
                    byType.Add(p.TypeId, p);
                    planners.Add(p);
                }
                foreach (var r in cm.Rules ?? new IProjectRule[0])
                {
                    if (r == null) diagnostics.Add(new RegistryDiagnostic(CompositionError.InvalidRule, moduleId));
                    else rules.Add(r);
                }
            }
            var declared = new List<string>(registry.CommandOwners.Keys);
            declared.Sort(StringComparer.Ordinal);
            foreach (var t in declared)
                if (!byType.ContainsKey(t)) diagnostics.Add(new RegistryDiagnostic(CompositionError.PlannerMissing, t));

            if (diagnostics.Count > 0) return null;
            return new ModuleComposition(registry, planners, rules);
        }

        public CommandCoordinator CreateCoordinator(ProjectState current, IProjectCommitStore store, int receiptRetention = 10000) =>
            new CommandCoordinator(current, Planners, Rules, store, receiptRetention);
    }
}
