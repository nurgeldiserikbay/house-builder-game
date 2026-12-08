using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Core.Contracts.Modules
{
    public static class RegistryError
    {
        public const string InvalidManifest = "INVALID_MANIFEST";
        public const string DuplicateModule = "DUPLICATE_MODULE";
        public const string DuplicateType = "DUPLICATE_TYPE";
        public const string CoreApiIncompatible = "CORE_API_INCOMPATIBLE";
        public const string MissingDependency = "MISSING_DEPENDENCY";
        public const string IncompatibleDependency = "INCOMPATIBLE_DEPENDENCY";
        public const string DependencyCycle = "DEPENDENCY_CYCLE";
        public const string TypeNotDeclared = "TYPE_NOT_DECLARED";
        public const string InvalidCodec = "INVALID_CODEC";
    }

    public readonly struct RegistryDiagnostic
    {
        public RegistryDiagnostic(string code, string subject)
        {
            Code = code;
            Subject = subject;
        }

        public string Code { get; }
        public string Subject { get; }
        public override string ToString() => Code + ":" + Subject;
    }

    /// <summary>
    /// Explicit, reflection-free codec for one component type (IL2CPP: no Activator/Type.GetType).
    /// Migrations are single steps v -> v+1 and must not drop unknown members.
    /// </summary>
    public interface IComponentCodec
    {
        string TypeId { get; }
        int CurrentVersion { get; }
        /// <summary>Migrate payload from <paramref name="fromVersion"/> to fromVersion+1.</summary>
        DataValue MigrateStep(int fromVersion, DataValue payload);
        /// <summary>Validate a payload at CurrentVersion; null when valid, otherwise an error code.</summary>
        string Validate(DataValue payload);
    }

    /// <summary>
    /// Optional codec capability for project copy/import (SAVE-12): rewrite every project-scoped ID inside a payload
    /// through <paramref name="map"/>. A payload that holds IDs but whose codec lacks this blocks a writable import.
    /// </summary>
    public interface IComponentRemapper
    {
        DataValue RemapIds(DataValue payload, Func<string, string> map);
    }

    /// <summary>Code-side module: manifest plus explicit codec instances (MOD-04 IGameModule.Register).</summary>
    public interface IGameModule
    {
        ModuleManifest Manifest { get; }
        IReadOnlyList<IComponentCodec> Codecs { get; }
    }

    /// <summary>Immutable registry published only after the whole graph validated (MOD-11).</summary>
    public sealed class ModuleRegistry
    {
        internal ModuleRegistry(IReadOnlyList<IGameModule> order, IReadOnlyDictionary<string, IComponentCodec> codecs,
            IReadOnlyDictionary<string, string> commandOwners)
        {
            ActivationOrder = order;
            Codecs = codecs;
            CommandOwners = commandOwners;
        }

        public static readonly ModuleRegistry Empty = new ModuleRegistry(new IGameModule[0],
            new Dictionary<string, IComponentCodec>(), new Dictionary<string, string>());

        /// <summary>Dependencies before dependents; ties broken by moduleId (deterministic).</summary>
        public IReadOnlyList<IGameModule> ActivationOrder { get; }
        public IReadOnlyDictionary<string, IComponentCodec> Codecs { get; }
        public IReadOnlyDictionary<string, string> CommandOwners { get; }
    }

    public static class ModuleRegistryBuilder
    {
        /// <summary>
        /// Staged build: validate every manifest, dependency (required + present optional), version range and
        /// type ownership, detect cycles, then publish. Any error returns no registry (fail closed).
        /// </summary>
        public static ModuleRegistry Build(IReadOnlyList<IGameModule> modules, ModuleVersion coreApi, out List<RegistryDiagnostic> diagnosticsOut)
        {
            var diagnostics = new List<RegistryDiagnostic>();
            diagnosticsOut = diagnostics;
            var byId = new Dictionary<string, IGameModule>(StringComparer.Ordinal);
            var versions = new Dictionary<string, ModuleVersion>(StringComparer.Ordinal);

            foreach (var mod in modules)
            {
                var m = mod.Manifest;
                if (m == null || !ModuleManifest.IsNamespacedId(m.ModuleId) || !ModuleVersion.TryParse(m.Version, out var ver) ||
                    !VersionRange.TryParse(m.CoreApiRange, out var coreRange))
                {
                    diagnostics.Add(new RegistryDiagnostic(RegistryError.InvalidManifest, m?.ModuleId ?? "<null>"));
                    continue;
                }
                if (byId.ContainsKey(m.ModuleId))
                {
                    diagnostics.Add(new RegistryDiagnostic(RegistryError.DuplicateModule, m.ModuleId));
                    continue;
                }
                if (!coreRange.Contains(coreApi)) diagnostics.Add(new RegistryDiagnostic(RegistryError.CoreApiIncompatible, m.ModuleId));
                byId[m.ModuleId] = mod;
                versions[m.ModuleId] = ver;
            }

            var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var kv in byId)
            {
                var m = kv.Value.Manifest;
                var deps = new List<string>();
                CheckDeps(m.RequiredModules, true);
                CheckDeps(m.OptionalModules, false);
                edges[kv.Key] = deps;

                void CheckDeps(IReadOnlyDictionary<string, string> map, bool required)
                {
                    foreach (var d in map)
                    {
                        if (!VersionRange.TryParse(d.Value, out var range) || !ModuleManifest.IsNamespacedId(d.Key))
                        {
                            diagnostics.Add(new RegistryDiagnostic(RegistryError.InvalidManifest, m.ModuleId + "->" + d.Key));
                            continue;
                        }
                        if (!versions.TryGetValue(d.Key, out var have))
                        {
                            if (required) diagnostics.Add(new RegistryDiagnostic(RegistryError.MissingDependency, m.ModuleId + "->" + d.Key));
                            continue; // absent optional: capability unavailable
                        }
                        if (!range.Contains(have)) diagnostics.Add(new RegistryDiagnostic(RegistryError.IncompatibleDependency, m.ModuleId + "->" + d.Key));
                        deps.Add(d.Key);
                    }
                }
            }

            // Type ownership: each component/command type declared once and codecs only for declared types.
            var codecs = new Dictionary<string, IComponentCodec>(StringComparer.Ordinal);
            var componentOwner = new Dictionary<string, string>(StringComparer.Ordinal);
            var commandOwner = new Dictionary<string, string>(StringComparer.Ordinal);
            var ids = new List<string>(byId.Keys);
            ids.Sort(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                var mod = byId[id];
                foreach (var t in mod.Manifest.ComponentTypes)
                {
                    if (!ModuleManifest.IsNamespacedId(t)) diagnostics.Add(new RegistryDiagnostic(RegistryError.InvalidManifest, t));
                    else if (componentOwner.ContainsKey(t)) diagnostics.Add(new RegistryDiagnostic(RegistryError.DuplicateType, t));
                    else componentOwner[t] = id;
                }
                foreach (var t in mod.Manifest.CommandTypes)
                {
                    if (!ModuleManifest.IsNamespacedId(t)) diagnostics.Add(new RegistryDiagnostic(RegistryError.InvalidManifest, t));
                    else if (commandOwner.ContainsKey(t)) diagnostics.Add(new RegistryDiagnostic(RegistryError.DuplicateType, t));
                    else commandOwner[t] = id;
                }
                foreach (var c in mod.Codecs ?? new IComponentCodec[0])
                {
                    if (c == null || c.CurrentVersion < 1) diagnostics.Add(new RegistryDiagnostic(RegistryError.InvalidCodec, id));
                    else if (!componentOwner.TryGetValue(c.TypeId, out var owner) || owner != id)
                        diagnostics.Add(new RegistryDiagnostic(RegistryError.TypeNotDeclared, c.TypeId));
                    else if (codecs.ContainsKey(c.TypeId)) diagnostics.Add(new RegistryDiagnostic(RegistryError.DuplicateType, c.TypeId));
                    else codecs[c.TypeId] = c;
                }
                foreach (var t in mod.Manifest.ComponentTypes)
                    if (componentOwner.TryGetValue(t, out var o) && o == id && !codecs.ContainsKey(t))
                        diagnostics.Add(new RegistryDiagnostic(RegistryError.InvalidCodec, t));
            }

            // Deterministic topological order (Kahn, smallest id first); leftover nodes form cycles.
            var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
            var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                indegree[id] = 0;
                dependents[id] = new List<string>();
            }
            foreach (var id in ids)
                foreach (var d in edges[id])
                {
                    indegree[id]++;
                    dependents[d].Add(id);
                }
            var ready = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var id in ids) if (indegree[id] == 0) ready.Add(id);
            var order = new List<IGameModule>();
            while (ready.Count > 0)
            {
                string next = ready.Min;
                ready.Remove(next);
                order.Add(byId[next]);
                foreach (var dep in dependents[next])
                    if (--indegree[dep] == 0) ready.Add(dep);
            }
            if (order.Count != ids.Count)
                foreach (var id in ids)
                    if (indegree[id] > 0) diagnostics.Add(new RegistryDiagnostic(RegistryError.DependencyCycle, id));

            if (diagnostics.Count > 0) return null;
            return new ModuleRegistry(order, codecs, commandOwner);
        }
    }

    /// <summary>Holds the published registry; a failed rebuild keeps the previous one intact (MOD-T11).</summary>
    public sealed class ModuleHost
    {
        public ModuleRegistry Current { get; private set; } = ModuleRegistry.Empty;

        public bool TryRebuild(IReadOnlyList<IGameModule> modules, ModuleVersion coreApi, out List<RegistryDiagnostic> diagnostics)
        {
            var built = ModuleRegistryBuilder.Build(modules, coreApi, out diagnostics);
            if (built == null) return false;
            Current = built;
            return true;
        }
    }
}
