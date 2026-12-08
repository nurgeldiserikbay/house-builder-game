using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Modules;

namespace HouseBuilder.Core.Catalog
{
    /// <summary>Provisional content ceilings (CAT-06/CAT-T13). Configurable; real budgets come from IMP-27/31 measurements.</summary>
    public sealed class CatalogLimits
    {
        /// <summary>Largest single platform artifact. Default = the 64 MiB envelope ceiling of SECURITY.md.</summary>
        public ulong MaxArtifactBytes { get; set; } = 64UL * 1024 * 1024;

        public static CatalogLimits Default => new CatalogLimits();
    }

    /// <summary>Validated, immutable catalog: taxonomy tree and every installed definition version, addressable by exact ref.</summary>
    public sealed class ContentCatalog
    {
        private readonly Dictionary<string, Category> _categories;
        private readonly Dictionary<string, List<Category>> _children;
        private readonly Dictionary<DefinitionRef, Definition> _definitions;
        private readonly Dictionary<string, List<int>> _versions;
        private readonly Dictionary<string, PackManifest> _packs;

        internal ContentCatalog(Dictionary<string, Category> categories, Dictionary<string, List<Category>> children,
            Dictionary<DefinitionRef, Definition> definitions, Dictionary<string, List<int>> versions, Dictionary<string, PackManifest> packs)
        {
            _categories = categories;
            _children = children;
            _definitions = definitions;
            _versions = versions;
            _packs = packs;
        }

        public static readonly ContentCatalog Empty = new ContentCatalog(new Dictionary<string, Category>(), new Dictionary<string, List<Category>>(),
            new Dictionary<DefinitionRef, Definition>(), new Dictionary<string, List<int>>(), new Dictionary<string, PackManifest>());

        public int DefinitionCount => _definitions.Count;

        public bool TryGetCategory(string id, out Category category) => _categories.TryGetValue(id ?? "", out category);

        /// <summary>Children of a category (null = roots) ordered by sortOrder, then ID ordinal (CAT-11). UI builds its tree from this.</summary>
        public IReadOnlyList<Category> Children(string parentId) =>
            _children.TryGetValue(parentId ?? "", out var list) ? list : (IReadOnlyList<Category>)new Category[0];

        /// <summary>Exact pinned lookup. Never substitutes another version (CAT-T20, SAVE-07).</summary>
        public bool TryResolve(DefinitionRef reference, out Definition definition) => _definitions.TryGetValue(reference, out definition);

        /// <summary>Installed versions of an ID, ascending.</summary>
        public IReadOnlyList<int> Versions(string id) => _versions.TryGetValue(id ?? "", out var v) ? v : (IReadOnlyList<int>)new int[0];

        /// <summary>Newest installed version, for new purchases only; existing instances keep their pinned ref.</summary>
        public Definition Latest(string id)
        {
            var v = Versions(id);
            return v.Count == 0 ? null : _definitions[new DefinitionRef(id, v[v.Count - 1])];
        }

        /// <summary>Latest version of every definition in a category, ordered by ID.</summary>
        public IReadOnlyList<Definition> InCategory(string categoryId)
        {
            var ids = new List<string>();
            foreach (var kv in _versions)
                if (_definitions[new DefinitionRef(kv.Key, kv.Value[kv.Value.Count - 1])].CategoryId == categoryId) ids.Add(kv.Key);
            ids.Sort(StringComparer.Ordinal);
            var result = new List<Definition>();
            foreach (var id in ids) result.Add(Latest(id));
            return result;
        }

        public bool TryGetPack(string packId, out PackManifest pack) => _packs.TryGetValue(packId ?? "", out pack);
    }

    public sealed class CatalogBuildResult
    {
        internal CatalogBuildResult(ContentCatalog catalog, IReadOnlyList<CatalogIssue> issues)
        {
            Catalog = catalog;
            Issues = issues;
        }

        /// <summary>Null when any issue was found: a catalog is activated whole or not at all.</summary>
        public ContentCatalog Catalog { get; }

        public IReadOnlyList<CatalogIssue> Issues { get; }
        public bool IsOk => Catalog != null;
    }

    /// <summary>
    /// IMP-11 catalog validator/resolver (CAT-04, CAT-06, CAT-11). Pure data checks, the same code for CI (validator) and
    /// the client (activation): taxonomy tree, pack API/module/pack dependencies and cycles, ID+version conflicts,
    /// categories, registered component types and versions, variants, logical asset keys, licenses and artifact sizes.
    /// Asset contents (meshes, textures, signatures) are checked by the content pipeline (IMP-27/31), not here.
    /// </summary>
    public static class CatalogBuilder
    {
        public static CatalogBuildResult Build(IReadOnlyList<PackManifest> packs, IReadOnlyList<Category> taxonomy, ModuleRegistry registry,
            ModuleVersion appApi, CatalogLimits limits = null)
        {
            limits = limits ?? CatalogLimits.Default;
            var issues = new List<CatalogIssue>();

            // ---- taxonomy (CAT-T18)
            var categories = new Dictionary<string, Category>(StringComparer.Ordinal);
            foreach (var c in taxonomy ?? new Category[0])
            {
                if (categories.ContainsKey(c.CategoryId)) issues.Add(new CatalogIssue(CatalogError.TaxonomyDuplicate, "taxonomy", c.CategoryId));
                else categories[c.CategoryId] = c;
            }
            foreach (var c in categories.Values)
                if (c.ParentId != null && !categories.ContainsKey(c.ParentId))
                    issues.Add(new CatalogIssue(CatalogError.TaxonomyMissingParent, "taxonomy", c.CategoryId + "->" + c.ParentId));
            var catIds = new List<string>(categories.Keys);
            catIds.Sort(StringComparer.Ordinal);
            foreach (var id in catIds)
            {
                // Walk up; more steps than categories means a cycle through this node's ancestry.
                var cur = categories[id];
                int steps = 0;
                while (cur.ParentId != null && categories.TryGetValue(cur.ParentId, out var parent) && steps <= categories.Count)
                {
                    cur = parent;
                    steps++;
                }
                if (steps > categories.Count) issues.Add(new CatalogIssue(CatalogError.TaxonomyCycle, "taxonomy", id));
            }
            var children = new Dictionary<string, List<Category>>(StringComparer.Ordinal);
            foreach (var c in categories.Values)
            {
                string key = c.ParentId ?? "";
                if (!children.TryGetValue(key, out var list)) children[key] = list = new List<Category>();
                list.Add(c);
            }
            foreach (var list in children.Values)
                list.Sort((a, b) => a.SortOrder != b.SortOrder ? a.SortOrder.CompareTo(b.SortOrder) : string.CompareOrdinal(a.CategoryId, b.CategoryId));

            // ---- packs: identity, API, modules, dependencies (CAT-04, CAT-T06)
            var byId = new SortedDictionary<string, PackManifest>(StringComparer.Ordinal);
            foreach (var p in packs ?? new PackManifest[0])
            {
                if (byId.ContainsKey(p.PackId)) issues.Add(new CatalogIssue(CatalogError.DuplicatePack, p.PackId));
                else byId[p.PackId] = p;
            }
            var moduleVersions = new Dictionary<string, ModuleVersion>(StringComparer.Ordinal);
            foreach (var m in registry.ActivationOrder)
                if (ModuleVersion.TryParse(m.Manifest.Version, out var mv)) moduleVersions[m.Manifest.ModuleId] = mv;

            foreach (var p in byId.Values)
            {
                if (!VersionRange.TryParse(p.AppApiRange, out var api) || !api.Contains(appApi))
                    issues.Add(new CatalogIssue(CatalogError.AppApiIncompatible, p.PackId + ".appApiRange", p.AppApiRange));
                foreach (var dep in p.RequiredModules)
                {
                    if (!moduleVersions.TryGetValue(dep.Key, out var have))
                        issues.Add(new CatalogIssue(CatalogError.MissingModule, p.PackId + ".requiredModules", dep.Key));
                    else if (!VersionRange.TryParse(dep.Value, out var r) || !r.Contains(have))
                        issues.Add(new CatalogIssue(CatalogError.IncompatibleModule, p.PackId + ".requiredModules", dep.Key));
                }
                foreach (var dep in p.RequiredPacks)
                {
                    if (!byId.TryGetValue(dep.Key, out var other))
                        issues.Add(new CatalogIssue(CatalogError.MissingPack, p.PackId + ".requiredPacks", dep.Key));
                    else if (!VersionRange.TryParse(dep.Value, out var r) || !r.Contains(other.Version))
                        issues.Add(new CatalogIssue(CatalogError.IncompatiblePack, p.PackId + ".requiredPacks", dep.Key));
                }
            }
            foreach (var id in PackCycles(byId)) issues.Add(new CatalogIssue(CatalogError.PackCycle, id));

            // ---- definitions (CAT-T04/05/19, SEC-T17, CAT-T16/17)
            var definitions = new Dictionary<DefinitionRef, Definition>();
            var origin = new Dictionary<DefinitionRef, string>();
            foreach (var p in byId.Values)
            {
                var licensed = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < p.Licenses.Count; i++)
                {
                    var key = p.Licenses[i].AssetKey;
                    if (!AssetKeys.IsValid(key)) issues.Add(new CatalogIssue(CatalogError.InvalidAssetKey, p.PackId + ".licenseManifest[" + i + "]", key));
                    licensed.Add(key);
                }

                for (int i = 0; i < p.Definitions.Count; i++)
                {
                    var d = p.Definitions[i];
                    string path = p.PackId + ":" + d.Ref;
                    if (definitions.TryGetValue(d.Ref, out var existing))
                    {
                        if (existing.ContentHash != d.ContentHash)
                            issues.Add(new CatalogIssue(CatalogError.DefinitionConflict, path, origin[d.Ref]));
                        continue; // identical copy shipped by two packs is fine
                    }
                    definitions[d.Ref] = d;
                    origin[d.Ref] = p.PackId;

                    if (!categories.ContainsKey(d.CategoryId)) issues.Add(new CatalogIssue(CatalogError.UnknownCategory, path + ".categoryId", d.CategoryId));
                    CheckComponents(d.Components, path + ".components", registry, issues);
                    var variantIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var v in d.Variants)
                    {
                        if (!variantIds.Add(v.VariantId)) issues.Add(new CatalogIssue(CatalogError.DuplicateVariant, path + ".variants", v.VariantId));
                        CheckComponents(v.ComponentOverrides, path + ".variants." + v.VariantId, registry, issues);
                    }
                    foreach (var a in d.AssetRefs)
                    {
                        string ap = path + ".assetRefs." + a.Key;
                        if (!AssetKeys.IsValid(a.Value)) issues.Add(new CatalogIssue(CatalogError.InvalidAssetKey, ap, a.Value));
                        else if (AssetKeys.IsExecutable(a.Value)) issues.Add(new CatalogIssue(CatalogError.ExecutableContent, ap, a.Value));
                        else if (!licensed.Contains(a.Value)) issues.Add(new CatalogIssue(CatalogError.MissingLicense, ap, a.Value));
                    }
                }

                var artifactKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < p.PlatformArtifacts.Count; i++)
                {
                    var a = p.PlatformArtifacts[i];
                    string ap = p.PackId + ".platformArtifacts[" + i + "]";
                    if (!AssetKeys.IsValid(a.ArtifactKey)) issues.Add(new CatalogIssue(CatalogError.InvalidAssetKey, ap, a.ArtifactKey));
                    else if (AssetKeys.IsExecutable(a.ArtifactKey)) issues.Add(new CatalogIssue(CatalogError.ExecutableContent, ap, a.ArtifactKey));
                    if (!artifactKeys.Add(a.Platform + "/" + a.ArtifactKey)) issues.Add(new CatalogIssue(CatalogError.DuplicateArtifact, ap, a.ArtifactKey));
                    if (a.ByteLength > limits.MaxArtifactBytes) issues.Add(new CatalogIssue(CatalogError.OversizedArtifact, ap, a.ArtifactKey));
                }
            }

            if (issues.Count > 0) return new CatalogBuildResult(null, issues);
            var versions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var r in definitions.Keys)
            {
                if (!versions.TryGetValue(r.Id, out var list)) versions[r.Id] = list = new List<int>();
                list.Add(r.Version);
            }
            foreach (var list in versions.Values) list.Sort();
            return new CatalogBuildResult(new ContentCatalog(categories, children, definitions, versions,
                new Dictionary<string, PackManifest>(byId, StringComparer.Ordinal)), issues);
        }

        private static void CheckComponents(IReadOnlyList<ComponentEnvelope> list, string path, ModuleRegistry registry, List<CatalogIssue> issues)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var env in list)
            {
                if (!seen.Add(env.TypeId))
                {
                    issues.Add(new CatalogIssue(CatalogError.DuplicateComponent, path, env.TypeId));
                    continue;
                }
                var (status, _, error) = ComponentDecoder.Upgrade(registry, env);
                switch (status)
                {
                    case EnvelopeStatus.UnknownTypePreserved:
                        issues.Add(new CatalogIssue(CatalogError.UnregisteredComponent, path, env.TypeId));
                        break;
                    case EnvelopeStatus.NewerVersionReadOnly:
                        issues.Add(new CatalogIssue(CatalogError.ComponentVersionNewer, path, env.TypeId));
                        break;
                    case EnvelopeStatus.Invalid:
                        issues.Add(new CatalogIssue(CatalogError.ComponentInvalid, path, env.TypeId + ":" + error));
                        break;
                }
            }
        }

        /// <summary>Packs on a requiredPacks cycle, sorted (DFS colouring; missing targets are reported separately).</summary>
        private static IEnumerable<string> PackCycles(SortedDictionary<string, PackManifest> packs)
        {
            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 new, 1 on stack, 2 done
            var onCycle = new SortedSet<string>(StringComparer.Ordinal);
            var stack = new List<string>();

            void Visit(string id)
            {
                state[id] = 1;
                stack.Add(id);
                var deps = new List<string>(packs[id].RequiredPacks.Keys);
                deps.Sort(StringComparer.Ordinal);
                foreach (var d in deps)
                {
                    if (!packs.ContainsKey(d)) continue;
                    state.TryGetValue(d, out int s);
                    if (s == 1)
                        for (int k = stack.LastIndexOf(d); k < stack.Count; k++) onCycle.Add(stack[k]);
                    else if (s == 0) Visit(d);
                }
                stack.RemoveAt(stack.Count - 1);
                state[id] = 2;
            }

            foreach (var id in packs.Keys)
                if (!state.ContainsKey(id)) Visit(id);
            return onCycle;
        }
    }

    /// <summary>Holds the active catalog; a failed rebuild keeps the previous one (atomic activation, CAT-07, CAT-T09).</summary>
    public sealed class CatalogHost
    {
        public ContentCatalog Current { get; private set; } = ContentCatalog.Empty;

        public CatalogBuildResult TryActivate(IReadOnlyList<PackManifest> packs, IReadOnlyList<Category> taxonomy, ModuleRegistry registry,
            ModuleVersion appApi, CatalogLimits limits = null)
        {
            var result = CatalogBuilder.Build(packs, taxonomy, registry, appApi, limits);
            if (result.IsOk) Current = result.Catalog;
            return result;
        }
    }
}
