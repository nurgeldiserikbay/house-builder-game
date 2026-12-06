using System;
using System.Security.Cryptography;
using System.Text;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>
    /// Deterministic entity IDs for planners (WM-09, WM-T11): a new entity's ID is derived from the
    /// command ID and a stable allocation key chosen by the planner (for example "wall/0/start"),
    /// never from dictionary order, time or randomness. Re-planning the same command on the same
    /// snapshot therefore yields the same IDs.
    ///
    /// Candidate profile "hb-entity-id-1" (to be ratified in docs, OD-05): RFC 4122 UUID version 5
    /// with namespace <see cref="Namespace"/> = uuid5(NAMESPACE_URL, "urn:house-builder:entity-id:1")
    /// and name = UTF-8 of "{commandId}/{allocationKey}". Python: uuid.uuid5(NS, f"{cmd}/{key}").
    /// </summary>
    public static class DeterministicIds
    {
        public static readonly EntityId Namespace = EntityId.Parse("b0b05bec-6b71-5f54-a0fe-3098988edbbc");

        public const int MaxAllocationKeyLength = 256;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static EntityId Derive(EntityId commandId, string allocationKey)
        {
            if (commandId.IsEmpty) throw new ArgumentException("commandId is empty");
            if (string.IsNullOrEmpty(allocationKey) || allocationKey.Length > MaxAllocationKeyLength)
                throw new ArgumentException("INVALID_ALLOCATION_KEY");
            byte[] name;
            try
            {
                name = StrictUtf8.GetBytes(commandId + "/" + allocationKey);
            }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("INVALID_ALLOCATION_KEY");
            }
            byte[] ns = Namespace.ToBytes();
            var input = new byte[ns.Length + name.Length];
            Buffer.BlockCopy(ns, 0, input, 0, ns.Length);
            Buffer.BlockCopy(name, 0, input, ns.Length, name.Length);
            byte[] hash;
            using (var sha1 = SHA1.Create()) hash = sha1.ComputeHash(input);
            var bytes = new byte[16];
            Buffer.BlockCopy(hash, 0, bytes, 0, 16);
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return EntityId.FromBytes(bytes);
        }
    }
}
