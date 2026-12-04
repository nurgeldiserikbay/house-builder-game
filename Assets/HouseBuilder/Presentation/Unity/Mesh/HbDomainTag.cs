using UnityEngine;

namespace HouseBuilder.Presentation.Unity.Mesh
{
    /// <summary>Links a generated GameObject to its domain element (stable id derived from the normalized graph).</summary>
    public sealed class HbDomainTag : MonoBehaviour
    {
        public const string Wall = "wall";
        public const string Floor = "floor";

        public string Kind;
        public string DomainId;
        /// <summary>Index into the presentation's wall or room list.</summary>
        public int Index;
    }
}
