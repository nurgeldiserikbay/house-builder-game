using System;
using System.Collections.Generic;
using HouseBuilder.Core.Contracts.Data;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>Stable decode error codes for world-state data.</summary>
    public static class WorldDecodeError
    {
        public const string Malformed = "WORLD_MALFORMED";
        public const string InvalidId = "WORLD_INVALID_ID";
        public const string InvalidNumber = "WORLD_INVALID_NUMBER";
        public const string UnsupportedFutureVersion = "UNSUPPORTED_FUTURE_VERSION";
    }

    public sealed class DecodeFailure
    {
        public DecodeFailure(string code, string path)
        {
            Code = code;
            Path = path;
        }

        public string Code { get; }

        /// <summary>JSON path of the offending member, e.g. "scene.entities[3].ownerId".</summary>
        public string Path { get; }

        public override string ToString() => Code + " at " + Path;
    }

    public readonly struct DecodeResult<T>
    {
        public readonly T Value;
        public readonly DecodeFailure Error;

        private DecodeResult(T value, DecodeFailure error)
        {
            Value = value;
            Error = error;
        }

        public bool IsOk => Error == null;
        public static DecodeResult<T> Ok(T value) => new DecodeResult<T>(value, null);
        public static DecodeResult<T> Fail(string code, string path) => new DecodeResult<T>(default, new DecodeFailure(code, path));
    }

    /// <summary>
    /// Decodes a world-state.v1 document into <see cref="ProjectState"/>. This is DATA_CONTRACTS layer 3/4
    /// groundwork, not a JSON Schema validator: it checks the members the domain interprets (IDs, owner and
    /// reference fields, 64-bit decimal strings, wall-node coordinates) and fails closed on them; everything
    /// else is carried as data. Domain invariants are a separate step (<see cref="WorldInvariants"/>).
    /// </summary>
    public static class ProjectStateCodec
    {
        /// <summary>
        /// World document ceilings from SECURITY.md (payload 32 MiB, 2M JSON nodes) — the same values the save
        /// envelope uses for its payload. The generic JSON defaults (100k members) are far too small for a world.
        /// </summary>
        public static JsonLimits WorldLimits => new JsonLimits { MaxLength = 32 * 1024 * 1024, MaxMembers = 2_000_000 };

        public static DecodeResult<ProjectState> Parse(string json, JsonLimits limits = null)
        {
            if (!CanonicalJson.TryParse(json, limits ?? WorldLimits, out var data, out var error))
                return DecodeResult<ProjectState>.Fail(error, "$");
            return Decode(data);
        }

        public static DecodeResult<ProjectState> Decode(DataValue root)
        {
            try
            {
                return DecodeResult<ProjectState>.Ok(DecodeRoot(root));
            }
            catch (Failure f)
            {
                return DecodeResult<ProjectState>.Fail(f.Code, f.Path);
            }
        }

        private sealed class Failure : Exception
        {
            public Failure(string code, string path) : base(code + " at " + path)
            {
                Code = code;
                Path = path;
            }

            public string Code { get; }
            public string Path { get; }
        }

        private static ProjectState DecodeRoot(DataValue root)
        {
            if (root == null || root.Kind != DataKind.Object) throw new Failure(WorldDecodeError.Malformed, "$");
            var version = Member(root, "schemaVersion", "schemaVersion");
            if (version.Kind != DataKind.Integer) throw new Failure(WorldDecodeError.Malformed, "schemaVersion");
            if (version.Integer > ProjectState.SupportedSchemaVersion)
                throw new Failure(WorldDecodeError.UnsupportedFutureVersion, "schemaVersion");
            if (version.Integer < 1) throw new Failure(WorldDecodeError.Malformed, "schemaVersion");

            var worldId = Id(root, "worldId", "worldId");
            ulong revision = UInt64(root, "revision", "revision");
            ulong floor = UInt64(root, "dedupFloorRevision", "dedupFloorRevision");
            string mode = Str(root, "modeId", "modeId");
            var scene = DecodeScene(Member(root, "scene", "scene"), "scene");

            var orders = new List<OrderSceneRef>();
            var ordersData = Arr(root, "orders", "orders");
            for (int i = 0; i < ordersData.Items.Count; i++)
            {
                string p = "orders[" + i + "]";
                var o = Obj(ordersData.Items[i], p);
                orders.Add(new OrderSceneRef(Id(o, "orderId", p + ".orderId"), DecodeScene(Member(o, "scene", p + ".scene"), p + ".scene")));
            }
            return new ProjectState(worldId, revision, floor, mode, scene, orders, root);
        }

        private static Scene DecodeScene(DataValue data, string path)
        {
            Obj(data, path);
            var scope = Id(data, "worldId", path + ".worldId");
            var entitiesData = Arr(data, "entities", path + ".entities");
            var entities = new List<WorldEntity>(entitiesData.Items.Count);
            for (int i = 0; i < entitiesData.Items.Count; i++)
                entities.Add(DecodeEntity(entitiesData.Items[i], path + ".entities[" + i + "]"));

            var inventory = new List<EntityId>();
            var inventoryData = Arr(data, "inventory", path + ".inventory");
            for (int i = 0; i < inventoryData.Items.Count; i++)
                CollectInventoryIds(inventoryData.Items[i], path + ".inventory[" + i + "]", inventory);
            return new Scene(scope, entities, inventory, data);
        }

        private static void CollectInventoryIds(DataValue value, string path, List<EntityId> ids)
        {
            if (value.Kind == DataKind.Object)
            {
                foreach (var m in value.Members)
                {
                    string p = path + "." + m.Key;
                    if ((m.Key == "entryId" || m.Key == "instanceId") && m.Value.Kind == DataKind.String)
                    {
                        if (!EntityId.TryParse(m.Value.String, out var id)) throw new Failure(WorldDecodeError.InvalidId, p);
                        ids.Add(id);
                    }
                    else if (m.Key != "state")
                    {
                        CollectInventoryIds(m.Value, p, ids);
                    }
                }
            }
            else if (value.Kind == DataKind.Array)
            {
                for (int i = 0; i < value.Items.Count; i++) CollectInventoryIds(value.Items[i], path + "[" + i + "]", ids);
            }
        }

        private static WorldEntity DecodeEntity(DataValue e, string path)
        {
            Obj(e, path);
            var id = Id(e, "entityId", path + ".entityId");
            string kind = Str(e, "kind", path + ".kind");
            var owner = Id(e, "ownerId", path + ".ownerId");
            var refs = new List<EntityReference>();
            long x = 0, z = 0;
            switch (kind)
            {
                case EntityKinds.WallNode:
                    x = Int64(e, "xMm", path + ".xMm");
                    z = Int64(e, "zMm", path + ".zMm");
                    break;
                case EntityKinds.WallSegment:
                    refs.Add(new EntityReference(ReferenceRoles.StartNode, Id(e, "startNodeId", path + ".startNodeId")));
                    refs.Add(new EntityReference(ReferenceRoles.EndNode, Id(e, "endNodeId", path + ".endNodeId")));
                    break;
                case EntityKinds.Property:
                    refs.Add(new EntityReference(ReferenceRoles.Terrain, Id(e, "terrainId", path + ".terrainId")));
                    break;
                case EntityKinds.Object:
                    if (e.Get("levelId") != null)
                        refs.Add(new EntityReference(ReferenceRoles.Level, Id(e, "levelId", path + ".levelId")));
                    var attachment = e.Get("attachment");
                    if (attachment != null)
                    {
                        Obj(attachment, path + ".attachment");
                        refs.Add(new EntityReference(ReferenceRoles.AttachmentHost,
                            Id(attachment, "providerEntityId", path + ".attachment.providerEntityId")));
                    }
                    break;
                case EntityKinds.FinishAssignment:
                    var surface = Member(e, "surfaceRef", path + ".surfaceRef");
                    Obj(surface, path + ".surfaceRef");
                    refs.Add(new EntityReference(ReferenceRoles.SurfaceProvider,
                        Id(surface, "providerEntityId", path + ".surfaceRef.providerEntityId")));
                    break;
            }
            return new WorldEntity(id, kind, owner, refs, x, z, e);
        }

        private static DataValue Member(DataValue obj, string key, string path)
        {
            var v = obj.Get(key);
            if (v == null) throw new Failure(WorldDecodeError.Malformed, path);
            return v;
        }

        private static DataValue Obj(DataValue v, string path)
        {
            if (v == null || v.Kind != DataKind.Object) throw new Failure(WorldDecodeError.Malformed, path);
            return v;
        }

        private static DataValue Arr(DataValue obj, string key, string path)
        {
            var v = Member(obj, key, path);
            if (v.Kind != DataKind.Array) throw new Failure(WorldDecodeError.Malformed, path);
            return v;
        }

        private static string Str(DataValue obj, string key, string path)
        {
            var v = Member(obj, key, path);
            if (v.Kind != DataKind.String) throw new Failure(WorldDecodeError.Malformed, path);
            return v.String;
        }

        private static EntityId Id(DataValue obj, string key, string path)
        {
            if (!EntityId.TryParse(Str(obj, key, path), out var id)) throw new Failure(WorldDecodeError.InvalidId, path);
            return id;
        }

        private static ulong UInt64(DataValue obj, string key, string path)
        {
            if (!DecimalText.TryParseUInt64(Str(obj, key, path), out var v)) throw new Failure(WorldDecodeError.InvalidNumber, path);
            return v;
        }

        private static long Int64(DataValue obj, string key, string path)
        {
            if (!DecimalText.TryParseInt64(Str(obj, key, path), out var v)) throw new Failure(WorldDecodeError.InvalidNumber, path);
            return v;
        }
    }
}
