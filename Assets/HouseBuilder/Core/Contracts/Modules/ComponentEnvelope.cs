using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Core.Contracts.Modules
{
    public enum EnvelopeStatus
    {
        /// <summary>Decoded and migrated to the codec's current version.</summary>
        Current,
        /// <summary>No codec (module absent/disabled): payload preserved verbatim, item unusable (MOD-T04).</summary>
        UnknownTypePreserved,
        /// <summary>Saved by a newer version than supported: preserved, project opens read-only (MOD-08).</summary>
        NewerVersionReadOnly,
        Invalid,
    }

    /// <summary>component-envelope.v1: typeId, schemaVersion, payload.</summary>
    public sealed class ComponentEnvelope
    {
        public ComponentEnvelope(string typeId, int schemaVersion, DataValue payload)
        {
            TypeId = typeId;
            SchemaVersion = schemaVersion;
            Payload = payload;
        }

        public string TypeId { get; }
        public int SchemaVersion { get; }
        public DataValue Payload { get; }

        public DataValue ToData() => DataValue.Object(new[]
        {
            new KeyValuePair<string, DataValue>("typeId", DataValue.Of(TypeId)),
            new KeyValuePair<string, DataValue>("schemaVersion", DataValue.Of(SchemaVersion)),
            new KeyValuePair<string, DataValue>("payload", Payload),
        });

        public static ComponentEnvelope FromData(DataValue v)
        {
            if (v == null || v.Kind != DataKind.Object || v.Members.Count != 3) return null;
            var t = v.Get("typeId");
            var s = v.Get("schemaVersion");
            var p = v.Get("payload");
            if (t?.Kind != DataKind.String || s?.Kind != DataKind.Integer || p?.Kind != DataKind.Object) return null;
            if (!ModuleManifest.IsNamespacedId(t.String) || s.Integer < 1 || s.Integer > int.MaxValue) return null;
            return new ComponentEnvelope(t.String, (int)s.Integer, p);
        }
    }

    public static class ComponentDecoder
    {
        /// <summary>Upgrade an envelope through single-step migrations; never drops data on unknown/newer input.</summary>
        public static (EnvelopeStatus status, ComponentEnvelope envelope, string error) Upgrade(ModuleRegistry registry, ComponentEnvelope env)
        {
            if (!registry.Codecs.TryGetValue(env.TypeId, out var codec)) return (EnvelopeStatus.UnknownTypePreserved, env, null);
            if (env.SchemaVersion > codec.CurrentVersion) return (EnvelopeStatus.NewerVersionReadOnly, env, null);
            var payload = env.Payload;
            for (int v = env.SchemaVersion; v < codec.CurrentVersion; v++)
            {
                payload = codec.MigrateStep(v, payload);
                if (payload == null || payload.Kind != DataKind.Object) return (EnvelopeStatus.Invalid, env, "MIGRATION_FAILED");
            }
            string err = codec.Validate(payload);
            if (err != null) return (EnvelopeStatus.Invalid, env, err);
            return (EnvelopeStatus.Current, new ComponentEnvelope(env.TypeId, codec.CurrentVersion, payload), null);
        }
    }
}
