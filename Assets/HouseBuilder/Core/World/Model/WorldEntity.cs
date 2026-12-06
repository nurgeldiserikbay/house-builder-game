using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>Entity kinds of world-entity.v1 (WM-02). Unknown kinds are kept as data (MOD-08).</summary>
    public static class EntityKinds
    {
        public const string Property = "property";
        public const string Building = "building";
        public const string Level = "level";
        public const string Foundation = "foundation";
        public const string WallNode = "wallNode";
        public const string WallSegment = "wallSegment";
        public const string Opening = "opening";
        public const string Slab = "slab";
        public const string Roof = "roof";
        public const string Object = "object";
        public const string RoomMetadata = "roomMetadata";
        public const string Terrain = "terrain";
        public const string TerrainChunk = "terrainChunk";
        public const string FinishAssignment = "finishAssignment";
        public const string Extension = "extension";

        private static readonly HashSet<string> Known = new HashSet<string>
        {
            Property, Building, Level, Foundation, WallNode, WallSegment, Opening, Slab, Roof, Object,
            RoomMetadata, Terrain, TerrainChunk, FinishAssignment, Extension,
        };

        public static bool IsKnown(string kind) => kind != null && Known.Contains(kind);
    }

    /// <summary>Role of a non-ownership reference from one entity to another (used by invariants and remap).</summary>
    public static class ReferenceRoles
    {
        public const string StartNode = "startNodeId";
        public const string EndNode = "endNodeId";
        public const string Level = "levelId";
        public const string AttachmentHost = "attachment.providerEntityId";
        public const string Terrain = "terrainId";
        public const string SurfaceProvider = "surfaceRef.providerEntityId";
    }

    public readonly struct EntityReference
    {
        public readonly string Role;
        public readonly EntityId Target;

        public EntityReference(string role, EntityId target)
        {
            Role = role;
            Target = target;
        }
    }

    /// <summary>
    /// Typed view of one world entity over its original data. Only identity, ownership, references and
    /// wall-node coordinates are interpreted here; every other member (including unknown ones) stays in
    /// <see cref="Data"/> untouched, so encode(decode(x)) is byte-identical (WM-T01, MOD-08).
    /// </summary>
    public sealed class WorldEntity
    {
        internal WorldEntity(EntityId id, string kind, EntityId ownerId, IReadOnlyList<EntityReference> references,
            long xMm, long zMm, DataValue data)
        {
            Id = id;
            Kind = kind;
            OwnerId = ownerId;
            References = references;
            XMm = xMm;
            ZMm = zMm;
            Data = data;
        }

        public EntityId Id { get; }
        public string Kind { get; }
        public EntityId OwnerId { get; }
        public IReadOnlyList<EntityReference> References { get; }

        /// <summary>Domain X of a wallNode in mm (0 for other kinds).</summary>
        public long XMm { get; }

        /// <summary>Domain Z of a wallNode in mm (0 for other kinds).</summary>
        public long ZMm { get; }

        public DataValue Data { get; }
        public bool IsKnownKind => EntityKinds.IsKnown(Kind);

        public EntityId Reference(string role)
        {
            foreach (var r in References)
                if (r.Role == role) return r.Target;
            return default;
        }
    }
}
