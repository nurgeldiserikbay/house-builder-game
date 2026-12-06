using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;

namespace HouseBuilder.Core.Catalog
{
    /// <summary>Immutable reference to one definition version (CAT-02). Saves pin it; a newer version never replaces it silently.</summary>
    public readonly struct DefinitionRef : IEquatable<DefinitionRef>, IComparable<DefinitionRef>
    {
        public DefinitionRef(string id, int version)
        {
            Id = id;
            Version = version;
        }

        public string Id { get; }
        public int Version { get; }

        public bool Equals(DefinitionRef o) => string.Equals(Id, o.Id, StringComparison.Ordinal) && Version == o.Version;
        public override bool Equals(object obj) => obj is DefinitionRef o && Equals(o);
        public override int GetHashCode() => (Id ?? "").GetHashCode() * 31 + Version;

        public int CompareTo(DefinitionRef o)
        {
            int c = string.CompareOrdinal(Id, o.Id);
            return c != 0 ? c : Version.CompareTo(o.Version);
        }

        public override string ToString() => Id + "@" + Version;
    }

    public sealed class DefinitionVariant
    {
        internal DefinitionVariant(string variantId, string localizationKey, IReadOnlyList<ComponentEnvelope> overrides)
        {
            VariantId = variantId;
            LocalizationKey = localizationKey;
            ComponentOverrides = overrides;
        }

        public string VariantId { get; }
        public string LocalizationKey { get; }
        public IReadOnlyList<ComponentEnvelope> ComponentOverrides { get; }
    }

    /// <summary>definition.v1: immutable catalog entry. <see cref="Data"/> is the original record (for hashing and pinning).</summary>
    public sealed class Definition
    {
        internal Definition(DefinitionRef reference, int schemaVersion, string kindId, string categoryId, string localizationKey,
            IReadOnlyList<ComponentEnvelope> components, IReadOnlyDictionary<string, string> assetRefs, IReadOnlyList<string> tags,
            IReadOnlyList<string> styles, IReadOnlyList<DefinitionVariant> variants, string priceRuleId, string unlockRuleId,
            string entitlementRef, DataValue data)
        {
            Ref = reference;
            SchemaVersion = schemaVersion;
            KindId = kindId;
            CategoryId = categoryId;
            LocalizationKey = localizationKey;
            Components = components;
            AssetRefs = assetRefs;
            Tags = tags;
            Styles = styles;
            Variants = variants;
            PriceRuleId = priceRuleId;
            UnlockRuleId = unlockRuleId;
            EntitlementRef = entitlementRef;
            Data = data;
        }

        public DefinitionRef Ref { get; }
        public int SchemaVersion { get; }
        public string KindId { get; }
        public string CategoryId { get; }
        public string LocalizationKey { get; }
        public IReadOnlyList<ComponentEnvelope> Components { get; }
        public IReadOnlyDictionary<string, string> AssetRefs { get; }
        public IReadOnlyList<string> Tags { get; }
        public IReadOnlyList<string> Styles { get; }
        public IReadOnlyList<DefinitionVariant> Variants { get; }
        public string PriceRuleId { get; }
        public string UnlockRuleId { get; }
        public string EntitlementRef { get; }
        public DataValue Data { get; }

        /// <summary>SHA-256 of the canonical record: two packs may ship the same ID+version only with identical content (CAT-T05).</summary>
        public string ContentHash => CanonicalJson.Sha256Hex(Data);
    }

    public sealed class PlatformArtifact
    {
        internal PlatformArtifact(string platform, string artifactKey, string sha256, ulong byteLength)
        {
            Platform = platform;
            ArtifactKey = artifactKey;
            Sha256 = sha256;
            ByteLength = byteLength;
        }

        public string Platform { get; }
        public string ArtifactKey { get; }
        public string Sha256 { get; }
        public ulong ByteLength { get; }
    }

    public sealed class LicenseEntry
    {
        internal LicenseEntry(string assetKey, string licenseId, string source, string attribution)
        {
            AssetKey = assetKey;
            LicenseId = licenseId;
            Source = source;
            Attribution = attribution;
        }

        public string AssetKey { get; }
        public string LicenseId { get; }
        public string Source { get; }
        public string Attribution { get; }
    }

    /// <summary>pack-manifest.v1 (CAT-04).</summary>
    public sealed class PackManifest
    {
        internal PackManifest(string packId, ModuleVersion version, string appApiRange, IReadOnlyDictionary<string, string> requiredModules,
            IReadOnlyDictionary<string, string> requiredPacks, IReadOnlyList<Definition> definitions, IReadOnlyList<PlatformArtifact> artifacts,
            IReadOnlyList<string> locales, IReadOnlyList<LicenseEntry> licenses, string signatureRef, DataValue data)
        {
            PackId = packId;
            Version = version;
            AppApiRange = appApiRange;
            RequiredModules = requiredModules;
            RequiredPacks = requiredPacks;
            Definitions = definitions;
            PlatformArtifacts = artifacts;
            Locales = locales;
            Licenses = licenses;
            SignatureRef = signatureRef;
            Data = data;
        }

        public string PackId { get; }
        public ModuleVersion Version { get; }
        public string AppApiRange { get; }
        public IReadOnlyDictionary<string, string> RequiredModules { get; }
        public IReadOnlyDictionary<string, string> RequiredPacks { get; }
        public IReadOnlyList<Definition> Definitions { get; }
        public IReadOnlyList<PlatformArtifact> PlatformArtifacts { get; }
        public IReadOnlyList<string> Locales { get; }
        public IReadOnlyList<LicenseEntry> Licenses { get; }
        public string SignatureRef { get; }
        public DataValue Data { get; }

        /// <summary>Manifest hash recorded in a world's catalogLock (CAT-04 lockfile).</summary>
        public string ManifestHash => CanonicalJson.Sha256Hex(Data);
    }

    public sealed class Category
    {
        internal Category(string categoryId, string parentId, string localizationKey, int sortOrder, IReadOnlyList<string> tags)
        {
            CategoryId = categoryId;
            ParentId = parentId;
            LocalizationKey = localizationKey;
            SortOrder = sortOrder;
            Tags = tags;
        }

        public string CategoryId { get; }
        public string ParentId { get; }
        public string LocalizationKey { get; }
        public int SortOrder { get; }
        public IReadOnlyList<string> Tags { get; }
    }

    /// <summary>
    /// Logical asset keys (SEC-T17): slash-separated segments of [A-Za-z0-9_-][A-Za-z0-9_.-]*, at most 256 chars.
    /// Rejects traversal, absolute and drive paths, URLs, query/fragment, percent-encoding and backslashes by construction.
    /// Executable file types are refused too (CAT-T17): packs carry data, never code.
    /// </summary>
    public static class AssetKeys
    {
        private static readonly Regex Segment = new Regex(@"^[A-Za-z0-9_-][A-Za-z0-9_.-]*$");

        private static readonly string[] ExecutableExtensions =
        {
            ".dll", ".so", ".dylib", ".exe", ".dex", ".jar", ".apk", ".aab", ".js", ".mjs", ".lua", ".py", ".cs", ".sh", ".bat",
            ".cmd", ".ps1", ".wasm",
        };

        public static bool IsValid(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 256) return false;
            foreach (var part in key.Split('/'))
                if (!Segment.IsMatch(part)) return false;
            return true;
        }

        public static bool IsExecutable(string key)
        {
            if (key == null) return false;
            foreach (var ext in ExecutableExtensions)
                if (key.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
