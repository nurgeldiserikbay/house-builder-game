using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HouseBuilder.Core.Catalog;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-11: catalog decoders, taxonomy, pack/definition validation and pinned resolution (CAT-T*, SEC-T17).</summary>
    public class CatalogTests
    {
        private static readonly ModuleVersion AppApi = new ModuleVersion(1, 0, 0);

        private sealed class Codec : IComponentCodec
        {
            public Codec(string typeId, int version)
            {
                TypeId = typeId;
                CurrentVersion = version;
            }

            public string TypeId { get; }
            public int CurrentVersion { get; }
            public DataValue MigrateStep(int fromVersion, DataValue payload) => payload;
            public string Validate(DataValue payload) => payload.Get("bad") == null ? null : "BAD_PAYLOAD";
        }

        private sealed class Module : IGameModule
        {
            public Module(string id, string version, params IComponentCodec[] codecs)
            {
                Manifest = new ModuleManifest(id, version, "^1.0.0", componentTypes: codecs.Select(c => c.TypeId).ToArray());
                Codecs = codecs;
            }

            public ModuleManifest Manifest { get; }
            public IReadOnlyList<IComponentCodec> Codecs { get; }
        }

        /// <summary>game.placement (v2 component) and game.surface (v1).</summary>
        private static ModuleRegistry Registry()
        {
            var r = ModuleRegistryBuilder.Build(new IGameModule[]
            {
                new Module("game.placement", "1.2.0", new Codec("game.placement.placement", 2)),
                new Module("game.surface", "1.0.0", new Codec("game.surface.surface", 1)),
            }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(r != null, string.Join(",", d));
            return r;
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private const string Taxonomy =
            "{\"categories\":[{\"categoryId\":\"furniture.root\",\"localizationKey\":\"category.furniture\",\"sortOrder\":0,\"tags\":[]}," +
            "{\"categoryId\":\"furniture.tables\",\"parentId\":\"furniture.root\",\"localizationKey\":\"category.tables\",\"sortOrder\":20,\"tags\":[]}," +
            "{\"categoryId\":\"furniture.chairs\",\"parentId\":\"furniture.root\",\"localizationKey\":\"category.chairs\",\"sortOrder\":10,\"tags\":[\"indoor\"]}]}";

        private static string Def(string id = "game.base.furniture.table_01", int version = 1, string category = "furniture.tables",
            string components = null, string assets = "{\"model\":\"base/table_01\"}", string extra = "")
        {
            components ??= "[{\"typeId\":\"game.placement.placement\",\"schemaVersion\":2,\"payload\":{\"allowedTags\":[\"floor\"]}}]";
            return "{\"id\":\"" + id + "\",\"version\":" + version + ",\"schemaVersion\":1,\"kindId\":\"game.object\",\"categoryId\":\"" + category +
                   "\",\"localizationKey\":\"item.x\",\"components\":" + components + ",\"assetRefs\":" + assets + extra + "}";
        }

        private static string Pack(string packId = "game.base", string defs = null, string version = "1.0.0", string appApi = "1.x",
            string modules = "{}", string packs = "{}", string artifacts = "[]", string licenses = null)
        {
            defs ??= Def();
            licenses ??= "[{\"assetKey\":\"base/table_01\",\"licenseId\":\"CC0-1.0\",\"source\":\"studio\",\"attribution\":\"\"}," +
                         "{\"assetKey\":\"base/table_02\",\"licenseId\":\"CC0-1.0\",\"source\":\"studio\",\"attribution\":\"\"}]";
            return "{\"packId\":\"" + packId + "\",\"version\":\"" + version + "\",\"schemaVersion\":1,\"appApiRange\":\"" + appApi +
                   "\",\"requiredModules\":" + modules + ",\"requiredPacks\":" + packs + ",\"definitions\":[" + defs + "]," +
                   "\"platformArtifacts\":" + artifacts + ",\"locales\":[\"ru\",\"en\",\"kk\"],\"licenseManifest\":" + licenses + "}";
        }

        private static PackManifest DecodePack(string json)
        {
            var issues = new List<CatalogIssue>();
            var p = CatalogCodec.DecodePack(Parse(json), issues);
            Assert.True(p != null, string.Join(", ", issues));
            return p;
        }

        private static IReadOnlyList<Category> DecodeTaxonomy(string json)
        {
            var issues = new List<CatalogIssue>();
            var t = CatalogCodec.DecodeTaxonomy(Parse(json), issues);
            Assert.True(t != null, string.Join(", ", issues));
            return t;
        }

        private static CatalogBuildResult Build(params string[] packs) =>
            CatalogBuilder.Build(packs.Select(DecodePack).ToList(), DecodeTaxonomy(Taxonomy), Registry(), AppApi);

        private static void AssertRejected(CatalogBuildResult r, string code, string subject = null)
        {
            Assert.Null(r.Catalog);
            Assert.Contains(r.Issues, i => i.Code == code && (subject == null || i.Subject == subject));
        }

        // ---- docs fixtures --------------------------------------------------------------------------------------

        [Fact]
        public void DocsPackAndTaxonomyFixturesDecode()
        {
            var issues = new List<CatalogIssue>();
            var pack = CatalogCodec.DecodePack(Parse(Fixtures.Text("Fixtures", "docs", "schema", "pack.valid.json")), issues);
            Assert.NotNull(pack);
            Assert.Equal("game.base", pack.PackId);
            Assert.Equal(new[] { "ru", "en", "kk" }, pack.Locales);
            Assert.Null(CatalogCodec.DecodePack(Parse(Fixtures.Text("Fixtures", "docs", "schema", "pack-missing-id.invalid.json")), issues));
            Assert.Contains(issues, i => i.Code == CatalogError.Malformed && i.Path.EndsWith(".packId"));

            var taxonomy = CatalogCodec.DecodeTaxonomy(Parse(Fixtures.Text("Fixtures", "docs", "schema", "taxonomy.valid.json")), new List<CatalogIssue>());
            Assert.Equal(new[] { "furniture.root", "furniture.chairs" }, taxonomy.Select(c => c.CategoryId));
            Assert.Null(CatalogCodec.DecodeTaxonomy(Parse(Fixtures.Text("Fixtures", "docs", "schema", "taxonomy-empty.invalid.json")), new List<CatalogIssue>()));

            var built = CatalogBuilder.Build(new[] { pack }, taxonomy, Registry(), AppApi);
            Assert.True(built.IsOk, string.Join(", ", built.Issues));
        }

        [Fact]
        public void AssetKeyVectorsMatchDocs()
        {
            using var doc = JsonDocument.Parse(Fixtures.Text("Fixtures", "docs", "security", "input.v1.json"));
            int n = 0;
            foreach (var c in doc.RootElement.GetProperty("keys").EnumerateArray())
            {
                string key = c.GetProperty("key").GetString();
                Assert.True(c.GetProperty("expected").GetBoolean() == AssetKeys.IsValid(key), key);
                n++;
            }
            Assert.True(n >= 12);
            Assert.False(AssetKeys.IsValid(new string('a', 257)));
        }

        [Theory]
        [InlineData("1.x", "1.0.0", true)]
        [InlineData("1.x", "1.9.3", true)]
        [InlineData("1.x", "2.0.0", false)]
        [InlineData("1.2.x", "1.2.7", true)]
        [InlineData("1.2.x", "1.3.0", false)]
        [InlineData("1.2.x", "1.1.9", false)]
        public void WildcardRanges(string range, string version, bool expected)
        {
            Assert.True(VersionRange.TryParse(range, out var r));
            Assert.True(ModuleVersion.TryParse(version, out var v));
            Assert.Equal(expected, r.Contains(v));
        }

        [Theory]
        [InlineData("x")]
        [InlineData("1.x.x")]
        [InlineData("01.x")]
        [InlineData("1.*")]
        public void BadWildcardsFailClosed(string range) => Assert.False(VersionRange.TryParse(range, out _));

        // ---- CAT-T01 / CAT-T02: new item and new category by data only ------------------------------------------------

        [Fact]
        public void NewItemAndCategoryAreDataOnly()
        {
            var r = Build(Pack());
            Assert.True(r.IsOk, string.Join(", ", r.Issues));
            var table = r.Catalog.InCategory("furniture.tables").Single();
            Assert.Equal(new DefinitionRef("game.base.furniture.table_01", 1), table.Ref);
            Assert.Equal("base/table_01", table.AssetRefs["model"]);
            // Category tree comes from taxonomy: sortOrder first (chairs 10 < tables 20), then ID.
            Assert.Equal(new[] { "furniture.root" }, r.Catalog.Children(null).Select(c => c.CategoryId));
            Assert.Equal(new[] { "furniture.chairs", "furniture.tables" }, r.Catalog.Children("furniture.root").Select(c => c.CategoryId));
        }

        [Fact]
        public void OldComponentVersionInDefinitionIsAccepted()
        {
            var r = Build(Pack(defs: Def(components: "[{\"typeId\":\"game.placement.placement\",\"schemaVersion\":1,\"payload\":{}}]")));
            Assert.True(r.IsOk, string.Join(", ", r.Issues));
        }

        // ---- CAT-T18 taxonomy ------------------------------------------------------------------------------------------

        [Fact]
        public void TaxonomyDuplicateMissingParentAndCycleRejected()
        {
            var registry = Registry();
            var pack = new[] { DecodePack(Pack(defs: Def(category: "furniture.root"))) };
            string Cat(string id, string parent) => "{\"categoryId\":\"" + id + "\"" + (parent == null ? "" : ",\"parentId\":\"" + parent + "\"") +
                                                    ",\"localizationKey\":\"k\",\"sortOrder\":0,\"tags\":[]}";
            CatalogBuildResult B(params string[] cats) =>
                CatalogBuilder.Build(pack, DecodeTaxonomy("{\"categories\":[" + string.Join(",", cats) + "]}"), registry, AppApi);

            AssertRejected(B(Cat("furniture.root", null), Cat("furniture.root", null)), CatalogError.TaxonomyDuplicate, "furniture.root");
            AssertRejected(B(Cat("furniture.root", null), Cat("furniture.sofas", "furniture.nope")), CatalogError.TaxonomyMissingParent);
            var cycle = B(Cat("furniture.root", null), Cat("furniture.a", "furniture.b"), Cat("furniture.b", "furniture.a"));
            AssertRejected(cycle, CatalogError.TaxonomyCycle, "furniture.a");
            Assert.Contains(cycle.Issues, i => i.Subject == "furniture.b");
            Assert.DoesNotContain(cycle.Issues, i => i.Subject == "furniture.root");
        }

        [Fact]
        public void DefinitionInUnknownCategoryRejected() =>
            AssertRejected(Build(Pack(defs: Def(category: "furniture.beds"))), CatalogError.UnknownCategory, "furniture.beds");

        // ---- CAT-T04: mechanics need a registered module ---------------------------------------------------------------

        [Fact]
        public void UnregisteredComponentOrMissingModuleRejected()
        {
            AssertRejected(Build(Pack(defs: Def(components: "[{\"typeId\":\"game.gardening.growth\",\"schemaVersion\":1,\"payload\":{}}]"))),
                CatalogError.UnregisteredComponent, "game.gardening.growth");
            AssertRejected(Build(Pack(modules: "{\"game.automation\":\"^1.0.0\"}")), CatalogError.MissingModule, "game.automation");
            AssertRejected(Build(Pack(modules: "{\"game.placement\":\"^2.0.0\"}")), CatalogError.IncompatibleModule, "game.placement");
            Assert.True(Build(Pack(modules: "{\"game.placement\":\"1.x\"}")).IsOk);
        }

        [Fact]
        public void NewerOrInvalidOrDuplicateComponentRejected()
        {
            AssertRejected(Build(Pack(defs: Def(components: "[{\"typeId\":\"game.placement.placement\",\"schemaVersion\":3,\"payload\":{}}]"))),
                CatalogError.ComponentVersionNewer);
            AssertRejected(Build(Pack(defs: Def(components: "[{\"typeId\":\"game.surface.surface\",\"schemaVersion\":1,\"payload\":{\"bad\":1}}]"))),
                CatalogError.ComponentInvalid, "game.surface.surface:BAD_PAYLOAD");
            AssertRejected(Build(Pack(defs: Def(components:
                    "[{\"typeId\":\"game.surface.surface\",\"schemaVersion\":1,\"payload\":{}},{\"typeId\":\"game.surface.surface\",\"schemaVersion\":1,\"payload\":{}}]"))),
                CatalogError.DuplicateComponent);
        }

        [Fact]
        public void AppApiOutsideRangeRejected() =>
            AssertRejected(Build(Pack(appApi: "2.x")), CatalogError.AppApiIncompatible);

        // ---- CAT-T05: ID + version conflicts -------------------------------------------------------------------------------

        [Fact]
        public void SameIdAndVersionWithDifferentContentRejected()
        {
            var conflict = Build(Pack(), Pack(packId: "game.extra", defs: Def(assets: "{\"model\":\"base/table_02\"}")));
            AssertRejected(conflict, CatalogError.DefinitionConflict, "game.base");
            Assert.True(Build(Pack(), Pack(packId: "game.extra")).IsOk); // identical copy is fine
            AssertRejected(Build(Pack(), Pack()), CatalogError.DuplicatePack);
        }

        // ---- CAT-T06: pack dependencies ---------------------------------------------------------------------------------

        [Fact]
        public void PackDependencyCycleAndMissingOrIncompatiblePackRejected()
        {
            var cycle = Build(Pack(packId: "game.a", packs: "{\"game.b\":\"^1.0.0\"}"), Pack(packId: "game.b", packs: "{\"game.a\":\"^1.0.0\"}", defs: Def(id: "game.b.x")),
                Pack(packId: "game.c", packs: "{\"game.a\":\"^1.0.0\"}", defs: Def(id: "game.c.x")));
            Assert.Null(cycle.Catalog);
            Assert.Equal(new[] { "game.a", "game.b" }, cycle.Issues.Where(i => i.Code == CatalogError.PackCycle).Select(i => i.Path));

            AssertRejected(Build(Pack(packs: "{\"game.christmas\":\"^1.0.0\"}")), CatalogError.MissingPack, "game.christmas");
            AssertRejected(Build(Pack(packId: "game.a", packs: "{\"game.b\":\"^2.0.0\"}"), Pack(packId: "game.b", defs: Def(id: "game.b.x"))),
                CatalogError.IncompatiblePack, "game.b");
            Assert.True(Build(Pack(packId: "game.a", packs: "{\"game.b\":\"1.x\"}"), Pack(packId: "game.b", defs: Def(id: "game.b.x"))).IsOk);
        }

        // ---- CAT-T13 / CAT-T16 / CAT-T17 / SEC-T17: assets ------------------------------------------------------------------

        private static string Artifact(string key, string bytes, string platform = "android") =>
            "{\"platform\":\"" + platform + "\",\"artifactKey\":\"" + key + "\",\"sha256\":\"" + new string('a', 64) + "\",\"byteLength\":\"" + bytes + "\"}";

        [Fact]
        public void OversizedOrDuplicateArtifactRejected()
        {
            Assert.True(Build(Pack(artifacts: "[" + Artifact("bundles/base_android", "67108864") + "]")).IsOk);
            AssertRejected(Build(Pack(artifacts: "[" + Artifact("bundles/base_android", "67108865") + "]")), CatalogError.OversizedArtifact);
            AssertRejected(Build(Pack(artifacts: "[" + Artifact("bundles/a", "1") + "," + Artifact("bundles/a", "2") + "]")), CatalogError.DuplicateArtifact);
            Assert.True(Build(Pack(artifacts: "[" + Artifact("bundles/a", "1") + "," + Artifact("bundles/a", "2", "ios") + "]")).IsOk);
        }

        [Fact]
        public void AssetWithoutLicenseRejected() =>
            AssertRejected(Build(Pack(licenses: "[]")), CatalogError.MissingLicense, "base/table_01");

        [Theory]
        [InlineData("../secrets")]
        [InlineData("https://evil.example/model")]
        [InlineData("base/%2e%2e/x")]
        public void UnsafeAssetKeyRejected(string key) =>
            AssertRejected(Build(Pack(defs: Def(assets: "{\"model\":\"" + key + "\"}"))), CatalogError.InvalidAssetKey, key);

        [Theory]
        [InlineData("base/plugin.dll")]
        [InlineData("base/logic.LUA")]
        [InlineData("base/run.js")]
        public void ExecutableContentRejected(string key)
        {
            AssertRejected(Build(Pack(defs: Def(assets: "{\"model\":\"" + key + "\"}"))), CatalogError.ExecutableContent, key);
            AssertRejected(Build(Pack(artifacts: "[" + Artifact(key, "10") + "]")), CatalogError.ExecutableContent, key);
        }

        // ---- CAT-T19 variants -------------------------------------------------------------------------------------------------

        [Fact]
        public void DuplicateVariantOrUnregisteredOverrideRejected()
        {
            string V(string id, string overrides = "[]") => "{\"variantId\":\"" + id + "\",\"localizationKey\":\"v\",\"componentOverrides\":" + overrides + "}";
            Assert.True(Build(Pack(defs: Def(extra: ",\"variants\":[" + V("oak") + "," + V("pine") + "]"))).IsOk);
            AssertRejected(Build(Pack(defs: Def(extra: ",\"variants\":[" + V("oak") + "," + V("oak") + "]"))), CatalogError.DuplicateVariant, "oak");
            AssertRejected(Build(Pack(defs: Def(extra: ",\"variants\":[" +
                    V("glow", "[{\"typeId\":\"game.lighting.light\",\"schemaVersion\":1,\"payload\":{}}]") + "]"))),
                CatalogError.UnregisteredComponent, "game.lighting.light");
        }

        // ---- CAT-T20 pinned versions, CAT-T09 atomic activation -----------------------------------------------------------------

        [Fact]
        public void OldPinnedDefinitionStillResolvesAfterNewerInstalled()
        {
            var r = Build(Pack(), Pack(packId: "game.update", defs: Def(version: 2, assets: "{\"model\":\"base/table_02\"}")));
            Assert.True(r.IsOk, string.Join(", ", r.Issues));
            Assert.True(r.Catalog.TryResolve(new DefinitionRef("game.base.furniture.table_01", 1), out var v1));
            Assert.Equal("base/table_01", v1.AssetRefs["model"]);
            Assert.Equal(2, r.Catalog.Latest("game.base.furniture.table_01").Ref.Version);
            Assert.Equal(new[] { 1, 2 }, r.Catalog.Versions("game.base.furniture.table_01"));
            Assert.False(r.Catalog.TryResolve(new DefinitionRef("game.base.furniture.table_01", 3), out _));
            Assert.Equal(2, r.Catalog.InCategory("furniture.tables").Single().Ref.Version);
        }

        [Fact]
        public void FailedActivationKeepsPreviousCatalog()
        {
            var host = new CatalogHost();
            var taxonomy = DecodeTaxonomy(Taxonomy);
            Assert.True(host.TryActivate(new[] { DecodePack(Pack()) }, taxonomy, Registry(), AppApi).IsOk);
            var active = host.Current;
            var bad = host.TryActivate(new[] { DecodePack(Pack()), DecodePack(Pack(packId: "game.extra", modules: "{\"game.automation\":\"^1.0.0\"}")) },
                taxonomy, Registry(), AppApi);
            Assert.False(bad.IsOk);
            Assert.Same(active, host.Current);
            Assert.Equal(1, host.Current.DefinitionCount);
        }

        // ---- strict decoding ----------------------------------------------------------------------------------------------------

        [Fact]
        public void UnknownFieldsAndBadValuesAreReportedWithPaths()
        {
            var issues = new List<CatalogIssue>();
            Assert.Null(CatalogCodec.DecodePack(Parse(Pack(defs: Def(extra: ",\"script\":\"run()\""))), issues));
            Assert.Contains(issues, i => i.Code == CatalogError.UnknownField && i.Path == "game.base.definitions[0].script");

            issues.Clear();
            Assert.Null(CatalogCodec.DecodePack(Parse(Pack(version: "1.0", artifacts: "[" + Artifact("a", "-1") + "]")), issues));
            Assert.Contains(issues, i => i.Path == "game.base.version");
            Assert.Contains(issues, i => i.Path == "game.base.platformArtifacts[0].byteLength");

            issues.Clear();
            Assert.Null(CatalogCodec.DecodePack(Parse(Pack().Replace("\"kk\"", "\"Kazakh\"")), issues));
            Assert.Contains(issues, i => i.Code == CatalogError.InvalidLocale && i.Subject == "Kazakh");

            issues.Clear();
            Assert.Null(CatalogCodec.DecodePack(Parse(Pack(defs: Def(extra: ",\"tags\":[\"a\",\"a\"]"))), issues));
            Assert.Contains(issues, i => i.Path == "game.base.definitions[0].tags[1]");
        }
    }
}
