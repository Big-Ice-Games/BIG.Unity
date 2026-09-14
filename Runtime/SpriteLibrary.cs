using System;
using UnityEngine;

namespace BIG.Unity
{
    /// <summary>
    /// Generic string id -> sprite map, for views that resolve simulation identifiers
    /// (unit archetypes, item ids, effect frames...) to sprites.
    /// </summary>
    [CreateAssetMenu(menuName = "BIG/Sprite Library", fileName = "SpriteLibrary")]
    public sealed class SpriteLibrary : ScriptableObject
    {
        [Serializable]
        public struct Entry
        {
            public string Id;
            public Sprite Sprite;
        }

        public Entry[] Entries;

        public Sprite Resolve(string id)
        {
            for (int i = 0; i < Entries.Length; i++)
            {
                if (Entries[i].Id == id) return Entries[i].Sprite;
            }
            Debug.LogWarning($"[SpriteLibrary] No sprite for id '{id}'.");
            return null;
        }
    }
}
