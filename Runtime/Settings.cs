using UnityEngine;

namespace BIG.Unity
{
    [CreateAssetMenu(fileName = "Settings", menuName = "BIG/Settings")]
    public class Settings : ScriptableObject
    {
        public uint SteamAppId;
        public string GoogleWorkbookDictionaryId;
    }
}
