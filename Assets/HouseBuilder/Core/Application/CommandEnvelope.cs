using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Core.Application
{
    /// <summary>
    /// command-envelope.v1 (WM-06, TX-09). <see cref="Digest"/> is SHA-256 of the canonical JSON of the whole
    /// envelope, so a replay with the same ID but a different actor, type, payload or revision is detectable (TX-T10).
    /// </summary>
    public sealed class CommandEnvelope
    {
        private CommandEnvelope(EntityId commandId, EntityId actorId, string typeId, long payloadVersion,
            ulong expectedRevision, ulong issuedRevision, DataValue payload, DataValue data)
        {
            CommandId = commandId;
            ActorId = actorId;
            TypeId = typeId;
            PayloadVersion = payloadVersion;
            ExpectedRevision = expectedRevision;
            IssuedRevision = issuedRevision;
            Payload = payload;
            Data = data;
            Digest = CanonicalJson.Sha256Hex(data);
        }

        public EntityId CommandId { get; }
        public EntityId ActorId { get; }
        public string TypeId { get; }
        public long PayloadVersion { get; }
        public ulong ExpectedRevision { get; }
        public ulong IssuedRevision { get; }
        public DataValue Payload { get; }
        public DataValue Data { get; }
        public string Digest { get; }

        public static CommandEnvelope Create(EntityId commandId, EntityId actorId, string typeId, ulong expectedRevision,
            ulong issuedRevision, DataValue payload, long payloadVersion = 1)
        {
            var data = DataValue.Object(new[]
            {
                Member("commandId", DataValue.Of(commandId.ToString())),
                Member("actorId", DataValue.Of(actorId.ToString())),
                Member("typeId", DataValue.Of(typeId)),
                Member("payloadVersion", DataValue.Of(payloadVersion)),
                Member("expectedRevision", DataValue.Of(DecimalText.Format(expectedRevision))),
                Member("issuedRevision", DataValue.Of(DecimalText.Format(issuedRevision))),
                Member("payload", payload),
            });
            return new CommandEnvelope(commandId, actorId, typeId, payloadVersion, expectedRevision, issuedRevision, payload, data);
        }

        /// <summary>Decodes an envelope; returns null on any malformed member (caller reports VALIDATION_FAILED).</summary>
        public static CommandEnvelope Decode(DataValue d)
        {
            if (d == null || d.Kind != DataKind.Object) return null;
            if (d.Members.Count != 7) return null; // additionalProperties: false
            if (!Id(d, "commandId", out var cmd) || !Id(d, "actorId", out var actor)) return null;
            var type = d.Get("typeId");
            var version = d.Get("payloadVersion");
            var payload = d.Get("payload");
            if (type == null || type.Kind != DataKind.String || version == null || version.Kind != DataKind.Integer ||
                version.Integer < 1 || version.Integer > int.MaxValue || payload == null || payload.Kind != DataKind.Object) return null;
            if (!Rev(d, "expectedRevision", out var expected) || !Rev(d, "issuedRevision", out var issued)) return null;
            return new CommandEnvelope(cmd, actor, type.String, version.Integer, expected, issued, payload, d);
        }

        private static bool Id(DataValue d, string key, out EntityId id)
        {
            id = default;
            var v = d.Get(key);
            return v != null && v.Kind == DataKind.String && EntityId.TryParse(v.String, out id);
        }

        private static bool Rev(DataValue d, string key, out ulong value)
        {
            value = 0;
            var v = d.Get(key);
            return v != null && v.Kind == DataKind.String && DecimalText.TryParseUInt64(v.String, out value);
        }

        internal static System.Collections.Generic.KeyValuePair<string, DataValue> Member(string k, DataValue v) =>
            new System.Collections.Generic.KeyValuePair<string, DataValue>(k, v);
    }
}
