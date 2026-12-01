using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-02 (S2) pure C# part: registry, codecs, canonical JSON. IL2CPP run is a separate, blocked step.</summary>
    public class ModuleRegistryTests
    {
        private static readonly ModuleVersion Core = new ModuleVersion(1, 0, 0);

        private sealed class PassCodec : IComponentCodec
        {
            public PassCodec(string typeId, int version = 1)
            {
                TypeId = typeId;
                CurrentVersion = version;
            }

            public string TypeId { get; }
            public int CurrentVersion { get; }
            public DataValue MigrateStep(int fromVersion, DataValue payload) => payload;
            public string Validate(DataValue payload) => null;
        }

        /// <summary>Extension proof module (MOD-T02): Growth v2 migrates v1 "water" (0..100) to "moisturePermille".</summary>
        private sealed class GrowthCodec : IComponentCodec
        {
            public string TypeId => "game.gardening.growth";
            public int CurrentVersion => 2;

            public DataValue MigrateStep(int fromVersion, DataValue payload)
            {
                if (fromVersion != 1) return null;
                var water = payload.Get("water");
                if (water?.Kind != DataKind.Integer) return null;
                return payload.Without("water").With("moisturePermille", DataValue.Of(water.Integer * 10));
            }

            public string Validate(DataValue payload)
            {
                var m = payload.Get("moisturePermille");
                return m?.Kind == DataKind.Integer && m.Integer >= 0 && m.Integer <= 1000 ? null : "INVALID_MOISTURE";
            }
        }

        private sealed class Module : IGameModule
        {
            public Module(ModuleManifest manifest, params IComponentCodec[] codecs)
            {
                Manifest = manifest;
                Codecs = codecs;
            }

            public ModuleManifest Manifest { get; }
            public IReadOnlyList<IComponentCodec> Codecs { get; }
        }

        private static Dictionary<string, string> Deps(params string[] pairs)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < pairs.Length; i += 2) d[pairs[i]] = pairs[i + 1];
            return d;
        }

        private static Module Placement() => new Module(
            new ModuleManifest("game.placement", "1.0.0", "^1.0.0", componentTypes: new[] { "game.placement.placement" }, commandTypes: new[] { "game.placement.place" }),
            new PassCodec("game.placement.placement"));

        private static Module Gardening(string placementRange = "^1.0.0") => new Module(
            new ModuleManifest("game.gardening", "1.0.0", "^1.0.0", requiredModules: Deps("game.placement", placementRange),
                componentTypes: new[] { "game.gardening.growth" }, commandTypes: new[] { "game.gardening.water_plant" }),
            new GrowthCodec());

        [Fact]
        public void MOD_T02_GardeningRegistersWithoutCoreChangesAndOrdersAfterDependency()
        {
            var reg = ModuleRegistryBuilder.Build(new IGameModule[] { Gardening(), Placement() }, Core, out var diag);
            Assert.Empty(diag);
            Assert.Equal(new[] { "game.placement", "game.gardening" }, reg.ActivationOrder.Select(m => m.Manifest.ModuleId));
            Assert.Equal("game.gardening", reg.CommandOwners["game.gardening.water_plant"]);
        }

        [Fact]
        public void MOD_T03_CyclesAndDuplicatesRejected()
        {
            var a = new Module(new ModuleManifest("game.a", "1.0.0", "^1.0.0", requiredModules: Deps("game.b", "^1.0.0")));
            var b = new Module(new ModuleManifest("game.b", "1.0.0", "^1.0.0", requiredModules: Deps("game.a", "^1.0.0")));
            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { a, b }, Core, out var d1));
            Assert.Contains(d1, x => x.Code == RegistryError.DependencyCycle);

            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { Placement(), Placement() }, Core, out var d2));
            Assert.Contains(d2, x => x.Code == RegistryError.DuplicateModule);

            var thief = new Module(new ModuleManifest("game.thief", "1.0.0", "^1.0.0", componentTypes: new[] { "game.placement.placement" }), new PassCodec("game.placement.placement"));
            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { Placement(), thief }, Core, out var d3));
            Assert.Contains(d3, x => x.Code == RegistryError.DuplicateType);
        }

        [Fact]
        public void MOD_T13_IncompatibleOrMissingDependencyAndCoreApiRejected()
        {
            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { Gardening("^2.0.0"), Placement() }, Core, out var d1));
            Assert.Contains(d1, x => x.Code == RegistryError.IncompatibleDependency);
            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { Gardening() }, Core, out var d2));
            Assert.Contains(d2, x => x.Code == RegistryError.MissingDependency);
            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { Placement() }, new ModuleVersion(2, 0, 0), out var d3));
            Assert.Contains(d3, x => x.Code == RegistryError.CoreApiIncompatible);

            var opt = new Module(new ModuleManifest("game.lights", "1.0.0", "^1.0.0", optionalModules: Deps("game.electricity", "^1.0.0")));
            Assert.NotNull(ModuleRegistryBuilder.Build(new IGameModule[] { opt }, Core, out _)); // absent optional is fine
            var elec = new Module(new ModuleManifest("game.electricity", "2.0.0", "^1.0.0"));
            Assert.Null(ModuleRegistryBuilder.Build(new IGameModule[] { opt, elec }, Core, out var d4)); // present but incompatible
            Assert.Contains(d4, x => x.Code == RegistryError.IncompatibleDependency);
        }

        [Fact]
        public void MOD_T11_FailedRebuildKeepsPreviousRegistry()
        {
            var host = new ModuleHost();
            Assert.True(host.TryRebuild(new IGameModule[] { Placement() }, Core, out _));
            var before = host.Current;
            Assert.False(host.TryRebuild(new IGameModule[] { Placement(), Gardening("^9.0.0") }, Core, out _));
            Assert.Same(before, host.Current);
            Assert.False(host.Current.Codecs.ContainsKey("game.gardening.growth"));
        }

        [Fact]
        public void CodecWithoutDeclarationOrDeclarationWithoutCodecRejected()
        {
            var noCodec = new Module(new ModuleManifest("game.x", "1.0.0", "^1.0.0", componentTypes: new[] { "game.x.thing" }));
            Assert.Contains(Diag(noCodec), x => x.Code == RegistryError.InvalidCodec);
            var undeclared = new Module(new ModuleManifest("game.y", "1.0.0", "^1.0.0"), new PassCodec("game.y.thing"));
            Assert.Contains(Diag(undeclared), x => x.Code == RegistryError.TypeNotDeclared);
            Assert.Contains(Diag(new Module(new ModuleManifest("Bad", "1.0.0", "^1.0.0"))), x => x.Code == RegistryError.InvalidManifest);
            Assert.Contains(Diag(new Module(new ModuleManifest("game.z", "1.0", "^1.0.0"))), x => x.Code == RegistryError.InvalidManifest);

            static List<RegistryDiagnostic> Diag(IGameModule m)
            {
                ModuleRegistryBuilder.Build(new[] { m }, Core, out var d);
                return d;
            }
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var err), err);
            return v;
        }

        [Fact]
        public void MOD_T05_OldComponentMigratesAndKeepsUnknownFields()
        {
            var reg = ModuleRegistryBuilder.Build(new IGameModule[] { Placement(), Gardening() }, Core, out _);
            var env = ComponentEnvelope.FromData(Parse("{\"typeId\":\"game.gardening.growth\",\"schemaVersion\":1,\"payload\":{\"water\":40,\"futureField\":{\"k\":[1,2]}}}"));
            var (status, upgraded, _) = ComponentDecoder.Upgrade(reg, env);
            Assert.Equal(EnvelopeStatus.Current, status);
            Assert.Equal(2, upgraded.SchemaVersion);
            Assert.Equal("{\"futureField\":{\"k\":[1,2]},\"moisturePermille\":400}", CanonicalJson.Write(upgraded.Payload));

            var bad = ComponentEnvelope.FromData(Parse("{\"typeId\":\"game.gardening.growth\",\"schemaVersion\":1,\"payload\":{\"water\":500}}"));
            Assert.Equal(EnvelopeStatus.Invalid, ComponentDecoder.Upgrade(reg, bad).status);
        }

        [Fact]
        public void MOD_T04_UnknownTypeAndNewerVersionArePreservedVerbatim()
        {
            var reg = ModuleRegistryBuilder.Build(new IGameModule[] { Placement() }, Core, out _); // gardening disabled
            string text = "{\"payload\":{\"water\":40,\"z\":\"keep\"},\"schemaVersion\":1,\"typeId\":\"game.gardening.growth\"}";
            var env = ComponentEnvelope.FromData(Parse(text));
            var (status, kept, _) = ComponentDecoder.Upgrade(reg, env);
            Assert.Equal(EnvelopeStatus.UnknownTypePreserved, status);
            Assert.Equal(text, CanonicalJson.Write(kept.ToData()));

            var full = ModuleRegistryBuilder.Build(new IGameModule[] { Placement(), Gardening() }, Core, out _);
            var newer = ComponentEnvelope.FromData(Parse("{\"typeId\":\"game.gardening.growth\",\"schemaVersion\":7,\"payload\":{}}"));
            Assert.Equal(EnvelopeStatus.NewerVersionReadOnly, ComponentDecoder.Upgrade(full, newer).status);
        }

        public static IEnumerable<object[]> ValidVectors() => Vectors("valid").Select(v => new object[] { v.GetProperty("id").GetString() });
        public static IEnumerable<object[]> InvalidVectors() => Vectors("invalid").Select(v => new object[] { v.GetProperty("id").GetString() });

        private static List<JsonElement> Vectors(string kind)
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName, "docs-pin.json"))) dir = dir.Parent;
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "Fixtures", "game", "canonical-json.v1.json")));
            return doc.RootElement.GetProperty(kind).EnumerateArray().Select(e => e.Clone()).ToList();
        }

        [Theory]
        [MemberData(nameof(ValidVectors))]
        public void OD05_CanonicalJsonMatchesPythonReference(string id)
        {
            var v = Vectors("valid").Single(x => x.GetProperty("id").GetString() == id);
            var parsed = Parse(v.GetProperty("input").GetString());
            Assert.Equal(v.GetProperty("canonical").GetString(), CanonicalJson.Write(parsed));
            Assert.Equal(v.GetProperty("sha256").GetString(), CanonicalJson.Sha256Hex(parsed));
            // Canonical form is a fixed point.
            Assert.Equal(CanonicalJson.Write(parsed), CanonicalJson.Write(Parse(CanonicalJson.Write(parsed))));
        }

        [Theory]
        [MemberData(nameof(InvalidVectors))]
        public void OD05_HostileJsonFailsClosed(string id)
        {
            var v = Vectors("invalid").Single(x => x.GetProperty("id").GetString() == id);
            Assert.False(CanonicalJson.TryParse(v.GetProperty("input").GetString(), out _, out var err));
            Assert.Equal(v.GetProperty("error").GetString(), err);
        }
    }
}
