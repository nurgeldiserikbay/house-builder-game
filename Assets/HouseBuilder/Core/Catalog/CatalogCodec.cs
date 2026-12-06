using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;

namespace HouseBuilder.Core.Catalog
{
    public readonly struct CatalogIssue
    {
        public CatalogIssue(string code, string path, string subject = null)
        {
            Code = code;
            Path = path;
            Subject = subject;
        }

        /// <summary>Stable code (CatalogError.*).</summary>
        public string Code { get; }

        /// <summary>Where: pack/definition/field path, e.g. game.base:definitions[2].components[0].typeId.</summary>
        public string Path { get; }

        public string Subject { get; }
        public override string ToString() => Code + "@" + Path + (Subject == null ? "" : " " + Subject);
    }

    public static class CatalogError
    {
        public const string Malformed = "CATALOG_MALFORMED";
        public const string UnknownField = "CATALOG_UNKNOWN_FIELD";
        public const string TaxonomyDuplicate = "TAXONOMY_DUPLICATE_ID";
        public const string TaxonomyMissingParent = "TAXONOMY_MISSING_PARENT";
        public const string TaxonomyCycle = "TAXONOMY_CYCLE";
        public const string DuplicatePack = "PACK_DUPLICATE";
        public const string AppApiIncompatible = "PACK_APP_API_INCOMPATIBLE";
        public const string MissingModule = "PACK_MISSING_MODULE";
        public const string IncompatibleModule = "PACK_INCOMPATIBLE_MODULE";
        public const string MissingPack = "PACK_MISSING_DEPENDENCY";
        public const string IncompatiblePack = "PACK_INCOMPATIBLE_DEPENDENCY";
        public const string PackCycle = "PACK_DEPENDENCY_CYCLE";
        public const string DefinitionConflict = "DEFINITION_ID_VERSION_CONFLICT";
        public const string UnknownCategory = "DEFINITION_UNKNOWN_CATEGORY";
        public const string UnregisteredComponent = "DEFINITION_UNREGISTERED_COMPONENT";
        public const string ComponentVersionNewer = "DEFINITION_COMPONENT_NEWER";
        public const string ComponentInvalid = "DEFINITION_COMPONENT_INVALID";
        public const string DuplicateComponent = "DEFINITION_DUPLICATE_COMPONENT";
        public const string DuplicateVariant = "DEFINITION_DUPLICATE_VARIANT";
        public const string InvalidAssetKey = "ASSET_KEY_INVALID";
        public const string ExecutableContent = "EXECUTABLE_CONTENT";
        public const string MissingLicense = "ASSET_LICENSE_MISSING";
        public const string OversizedArtifact = "ARTIFACT_OVERSIZED";
        public const string DuplicateArtifact = "ARTIFACT_DUPLICATE";
        public const string InvalidLocale = "LOCALE_INVALID";
    }

    /// <summary>
    /// Strict decoders for definition.v1, pack-manifest.v1 and taxonomy.v1 (schemas have additionalProperties:false, so an
    /// unknown field is an error here — unlike saves, catalog input is release content that must match the contract exactly).
    /// Every problem is collected with its path; a record with problems is not returned.
    /// </summary>
    public static class CatalogCodec
    {
        private static readonly Regex Sha256 = new Regex("^[a-f0-9]{64}$");
        private static readonly Regex UInt64Text = new Regex("^(0|[1-9][0-9]{0,19})$");
        private static readonly Regex Locale = new Regex("^[a-z]{2,3}(-[A-Z]{2})?$");
        private static readonly HashSet<string> Platforms = new HashSet<string>(StringComparer.Ordinal) { "android", "ios", "web", "editor" };

        public static IReadOnlyList<Category> DecodeTaxonomy(DataValue v, List<CatalogIssue> issues)
        {
            var r = new Reader(issues);
            int before = issues.Count;
            if (!r.Object(v, "taxonomy", new[] { "categories" }, new[] { "categories" })) return null;
            var list = r.Array(v.Get("categories"), "taxonomy.categories", 1, 4096);
            var result = new List<Category>();
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
            {
                string p = "taxonomy.categories[" + i + "]";
                var c = list[i];
                if (!r.Object(c, p, new[] { "categoryId", "parentId", "localizationKey", "sortOrder", "tags" },
                        new[] { "categoryId", "localizationKey", "sortOrder", "tags" })) continue;
                string id = r.Namespaced(c.Get("categoryId"), p + ".categoryId");
                string parent = c.Get("parentId") == null ? null : r.Namespaced(c.Get("parentId"), p + ".parentId");
                string loc = r.Text(c.Get("localizationKey"), p + ".localizationKey", 1, 128);
                long sort = r.Int(c.Get("sortOrder"), p + ".sortOrder", 0, 100000);
                var tags = r.Strings(c.Get("tags"), p + ".tags", 64, 128, false);
                result.Add(new Category(id, parent, loc, (int)sort, tags));
            }
            return issues.Count == before ? result : null;
        }

        public static Definition DecodeDefinition(DataValue v, string path, List<CatalogIssue> issues)
        {
            var r = new Reader(issues);
            int before = issues.Count;
            if (!r.Object(v, path, new[]
                {
                    "id", "version", "schemaVersion", "kindId", "categoryId", "localizationKey", "components", "assetRefs", "priceRuleId",
                    "tags", "styles", "variants", "unlockRuleId", "entitlementRef",
                }, new[] { "id", "version", "schemaVersion", "kindId", "categoryId", "localizationKey", "components", "assetRefs" }))
                return null;
            string id = r.Namespaced(v.Get("id"), path + ".id");
            long version = r.Int(v.Get("version"), path + ".version", 1, int.MaxValue);
            long schema = r.Int(v.Get("schemaVersion"), path + ".schemaVersion", 1, int.MaxValue);
            string kind = r.Namespaced(v.Get("kindId"), path + ".kindId");
            string category = r.Namespaced(v.Get("categoryId"), path + ".categoryId");
            string loc = r.Text(v.Get("localizationKey"), path + ".localizationKey", 1, 128);
            var components = r.Envelopes(v.Get("components"), path + ".components");
            var assets = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var assetData = v.Get("assetRefs");
            if (assetData?.Kind != DataKind.Object || assetData.Members.Count > 64) r.Fail(path + ".assetRefs");
            else
                foreach (var m in assetData.Members)
                    assets[m.Key] = r.Text(m.Value, path + ".assetRefs." + m.Key, 1, 256);
            string price = Optional(r, v, "priceRuleId", path);
            string unlock = Optional(r, v, "unlockRuleId", path);
            string entitlement = Optional(r, v, "entitlementRef", path);
            var tags = v.Get("tags") == null ? new string[0] : r.Strings(v.Get("tags"), path + ".tags", 64, 64, true);
            var styles = v.Get("styles") == null ? new string[0] : r.Strings(v.Get("styles"), path + ".styles", 64, 128, false);
            var variants = new List<DefinitionVariant>();
            if (v.Get("variants") != null)
            {
                var vs = r.Array(v.Get("variants"), path + ".variants", 0, 128);
                for (int i = 0; vs != null && i < vs.Count; i++)
                {
                    string vp = path + ".variants[" + i + "]";
                    if (!r.Object(vs[i], vp, new[] { "variantId", "localizationKey", "componentOverrides" },
                            new[] { "variantId", "localizationKey", "componentOverrides" })) continue;
                    variants.Add(new DefinitionVariant(r.Text(vs[i].Get("variantId"), vp + ".variantId", 1, 128),
                        r.Text(vs[i].Get("localizationKey"), vp + ".localizationKey", 1, 128),
                        r.Envelopes(vs[i].Get("componentOverrides"), vp + ".componentOverrides")));
                }
            }
            if (issues.Count != before) return null;
            return new Definition(new DefinitionRef(id, (int)version), (int)schema, kind, category, loc, components, assets, tags, styles,
                variants, price, unlock, entitlement, v);
        }

        public static PackManifest DecodePack(DataValue v, List<CatalogIssue> issues)
        {
            var r = new Reader(issues);
            int before = issues.Count;
            string id0 = v?.Get("packId")?.String ?? "pack";
            if (!r.Object(v, id0, new[]
                {
                    "packId", "version", "schemaVersion", "appApiRange", "requiredModules", "requiredPacks", "definitions",
                    "platformArtifacts", "locales", "licenseManifest", "signatureRef",
                }, new[]
                {
                    "packId", "version", "schemaVersion", "appApiRange", "requiredModules", "requiredPacks", "definitions",
                    "platformArtifacts", "locales", "licenseManifest",
                }))
                return null;
            string packId = r.Namespaced(v.Get("packId"), id0 + ".packId");
            string p = packId ?? id0;
            string versionText = r.Text(v.Get("version"), p + ".version", 1, 256);
            ModuleVersion version = default;
            if (versionText != null && !ModuleVersion.TryParse(versionText, out version)) r.Fail(p + ".version");
            if (v.Get("schemaVersion")?.Kind != DataKind.Integer || v.Get("schemaVersion").Integer != 1) r.Fail(p + ".schemaVersion");
            string appApi = r.Text(v.Get("appApiRange"), p + ".appApiRange", 1, 256);
            if (appApi != null && !VersionRange.TryParse(appApi, out _)) r.Fail(p + ".appApiRange");
            var modules = r.RangeMap(v.Get("requiredModules"), p + ".requiredModules");
            var packs = r.RangeMap(v.Get("requiredPacks"), p + ".requiredPacks");

            var definitions = new List<Definition>();
            var defs = r.Array(v.Get("definitions"), p + ".definitions", 0, 10000);
            for (int i = 0; defs != null && i < defs.Count; i++)
            {
                var d = DecodeDefinition(defs[i], p + ".definitions[" + i + "]", issues);
                if (d != null) definitions.Add(d);
            }

            var artifacts = new List<PlatformArtifact>();
            var arts = r.Array(v.Get("platformArtifacts"), p + ".platformArtifacts", 0, 1000);
            for (int i = 0; arts != null && i < arts.Count; i++)
            {
                string ap = p + ".platformArtifacts[" + i + "]";
                var a = arts[i];
                var all = new[] { "platform", "artifactKey", "sha256", "byteLength" };
                if (!r.Object(a, ap, all, all)) continue;
                string platform = r.Text(a.Get("platform"), ap + ".platform", 1, 16);
                if (platform != null && !Platforms.Contains(platform)) r.Fail(ap + ".platform");
                string key = r.Text(a.Get("artifactKey"), ap + ".artifactKey", 1, 256);
                string sha = r.Text(a.Get("sha256"), ap + ".sha256", 64, 64);
                if (sha != null && !Sha256.IsMatch(sha)) r.Fail(ap + ".sha256");
                string len = r.Text(a.Get("byteLength"), ap + ".byteLength", 1, 20);
                ulong bytes = 0;
                if (len != null && (!UInt64Text.IsMatch(len) || !ulong.TryParse(len, out bytes))) r.Fail(ap + ".byteLength");
                artifacts.Add(new PlatformArtifact(platform, key, sha, bytes));
            }

            var locales = r.Strings(v.Get("locales"), p + ".locales", 64, 256, false);
            if (locales != null)
                for (int i = 0; i < locales.Count; i++)
                    if (!Locale.IsMatch(locales[i])) issues.Add(new CatalogIssue(CatalogError.InvalidLocale, p + ".locales[" + i + "]", locales[i]));

            var licenses = new List<LicenseEntry>();
            var lic = r.Array(v.Get("licenseManifest"), p + ".licenseManifest", 0, 100000);
            for (int i = 0; lic != null && i < lic.Count; i++)
            {
                string lp = p + ".licenseManifest[" + i + "]";
                var all = new[] { "assetKey", "licenseId", "source", "attribution" };
                if (!r.Object(lic[i], lp, all, all)) continue;
                licenses.Add(new LicenseEntry(r.Text(lic[i].Get("assetKey"), lp + ".assetKey", 1, 256),
                    r.Text(lic[i].Get("licenseId"), lp + ".licenseId", 1, 256), r.Text(lic[i].Get("source"), lp + ".source", 0, 256),
                    r.Text(lic[i].Get("attribution"), lp + ".attribution", 0, 256)));
            }
            string signature = v.Get("signatureRef") == null ? null : r.Text(v.Get("signatureRef"), p + ".signatureRef", 1, 256);
            if (issues.Count != before) return null;
            return new PackManifest(packId, version, appApi, modules, packs, definitions, artifacts, locales, licenses, signature, v);
        }

        private static string Optional(Reader r, DataValue v, string key, string path) =>
            v.Get(key) == null ? null : r.Namespaced(v.Get(key), path + "." + key);

        private sealed class Reader
        {
            private readonly List<CatalogIssue> _issues;

            public Reader(List<CatalogIssue> issues) { _issues = issues; }

            public void Fail(string path) => _issues.Add(new CatalogIssue(CatalogError.Malformed, path));

            public bool Object(DataValue v, string path, string[] allowed, string[] required)
            {
                if (v == null || v.Kind != DataKind.Object)
                {
                    Fail(path);
                    return false;
                }
                bool ok = true;
                var allow = new HashSet<string>(allowed, StringComparer.Ordinal);
                foreach (var m in v.Members)
                    if (!allow.Contains(m.Key))
                    {
                        _issues.Add(new CatalogIssue(CatalogError.UnknownField, path + "." + m.Key));
                        ok = false;
                    }
                foreach (var k in required)
                    if (v.Get(k) == null)
                    {
                        Fail(path + "." + k);
                        ok = false;
                    }
                return ok;
            }

            public IReadOnlyList<DataValue> Array(DataValue v, string path, int min, int max)
            {
                if (v == null || v.Kind != DataKind.Array || v.Items.Count < min || v.Items.Count > max)
                {
                    Fail(path);
                    return null;
                }
                return v.Items;
            }

            public string Text(DataValue v, string path, int min, int max)
            {
                if (v == null || v.Kind != DataKind.String || v.String.Length < min || v.String.Length > max)
                {
                    Fail(path);
                    return null;
                }
                return v.String;
            }

            public string Namespaced(DataValue v, string path)
            {
                if (v == null || v.Kind != DataKind.String || !ModuleManifest.IsNamespacedId(v.String))
                {
                    Fail(path);
                    return null;
                }
                return v.String;
            }

            public long Int(DataValue v, string path, long min, long max)
            {
                if (v == null || v.Kind != DataKind.Integer || v.Integer < min || v.Integer > max)
                {
                    Fail(path);
                    return min;
                }
                return v.Integer;
            }

            public IReadOnlyList<string> Strings(DataValue v, string path, int maxItems, int maxLength, bool unique)
            {
                var items = Array(v, path, 0, maxItems);
                var result = new List<string>();
                if (items == null) return result;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < items.Count; i++)
                {
                    string s = Text(items[i], path + "[" + i + "]", 1, maxLength);
                    if (s == null) continue;
                    if (unique && !seen.Add(s)) Fail(path + "[" + i + "]");
                    result.Add(s);
                }
                return result;
            }

            public IReadOnlyList<ComponentEnvelope> Envelopes(DataValue v, string path)
            {
                var items = Array(v, path, 0, 64);
                var result = new List<ComponentEnvelope>();
                for (int i = 0; items != null && i < items.Count; i++)
                {
                    var e = ComponentEnvelope.FromData(items[i]);
                    if (e == null) Fail(path + "[" + i + "]");
                    else result.Add(e);
                }
                return result;
            }

            public IReadOnlyDictionary<string, string> RangeMap(DataValue v, string path)
            {
                var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
                if (v == null || v.Kind != DataKind.Object || v.Members.Count > 256)
                {
                    Fail(path);
                    return result;
                }
                foreach (var m in v.Members)
                {
                    if (!ModuleManifest.IsNamespacedId(m.Key)) Fail(path + "." + m.Key);
                    string range = Text(m.Value, path + "." + m.Key, 1, 256);
                    if (range != null && !VersionRange.TryParse(range, out _)) Fail(path + "." + m.Key);
                    result[m.Key] = range;
                }
                return result;
            }
        }
    }
}
