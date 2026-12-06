using System.Collections.Generic;

namespace HouseBuilder.Core.World.Model
{
    /// <summary>
    /// Derived lookup over one scene: entity by ID and children by owner (WM-01 "индексы детей производные").
    /// Never saved; rebuilding it never changes the snapshot (WM-T10). Children are sorted by ID.
    /// </summary>
    public sealed class WorldIndex
    {
        private static readonly IReadOnlyList<WorldEntity> None = new WorldEntity[0];
        private readonly Dictionary<EntityId, WorldEntity> _byId = new Dictionary<EntityId, WorldEntity>();
        private readonly Dictionary<EntityId, List<WorldEntity>> _children = new Dictionary<EntityId, List<WorldEntity>>();

        public WorldIndex(Scene scene)
        {
            Scene = scene;
            foreach (var e in scene.Entities)
            {
                if (!_byId.ContainsKey(e.Id)) _byId.Add(e.Id, e);
                if (!_children.TryGetValue(e.OwnerId, out var list)) _children.Add(e.OwnerId, list = new List<WorldEntity>());
                list.Add(e);
            }
            foreach (var list in _children.Values) list.Sort((a, b) => a.Id.CompareTo(b.Id));
        }

        public Scene Scene { get; }

        public bool TryGet(EntityId id, out WorldEntity entity) => _byId.TryGetValue(id, out entity);

        public IReadOnlyList<WorldEntity> ChildrenOf(EntityId ownerId) =>
            _children.TryGetValue(ownerId, out var list) ? list : None;

        public IEnumerable<WorldEntity> ChildrenOf(EntityId ownerId, string kind)
        {
            foreach (var e in ChildrenOf(ownerId))
                if (e.Kind == kind) yield return e;
        }
    }
}
