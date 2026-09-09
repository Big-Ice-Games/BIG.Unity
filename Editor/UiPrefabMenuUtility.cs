using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BIG.Unity.Editor
{
    /// <summary>
    /// Shared helper for registering prefab-based UI elements under GameObject > UI menu.
    /// Usage in any plugin or game editor code:
    /// <code>
    /// [MenuItem("GameObject/UI/BIG/Big Button", false, 10)]
    /// private static void CreateBigButton(MenuCommand command) => UiPrefabMenuUtility.Instantiate("BigButton", command);
    /// </code>
    /// </summary>
    public static class UiPrefabMenuUtility
    {
        /// <summary>
        /// Instantiate UI prefab (found by name, works both in Assets and in installed packages)
        /// under the clicked object or under a Canvas — creating Canvas and EventSystem when the scene has none.
        /// </summary>
        public static void Instantiate(string prefabName, MenuCommand menuCommand, bool requireCanvas)
        {
            var guids = AssetDatabase.FindAssets($"{prefabName} t:Prefab");
            if (guids.Length == 0)
            {
                Debug.LogError($"[BIG] Prefab '{prefabName}' not found.");
                return;
            }

            InstantiateByGuid(guids[0], menuCommand, requireCanvas);
        }

        /// <summary>
        /// Instantiate prefab directly by its asset GUID (stable across Assets and installed packages).
        /// Used by code generated from <see cref="ScriptableAssets"/>.
        /// </summary>
        public static void InstantiateByGuid(string guid, MenuCommand menuCommand, bool requireCanvas)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            if (prefab == null)
            {
                Debug.LogError($"[BIG] Prefab with guid '{guid}' not found. Regenerate menu items.");
                return;
            }

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);

            var parent = menuCommand.context as GameObject;
            if (requireCanvas)
            {
                if (parent == null || parent.GetComponentInParent<Canvas>() == null)
                    parent = GetOrCreateCanvas();
            }

            GameObjectUtility.SetParentAndAlign(instance, parent);
            Undo.RegisterCreatedObjectUndo(instance, $"Create {prefab.name}");
            Selection.activeGameObject = instance;
        }

        private static GameObject GetOrCreateCanvas()
        {
            var canvas = Object.FindAnyObjectByType<Canvas>();
            if (canvas != null) return canvas.gameObject;

            var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            Undo.RegisterCreatedObjectUndo(canvasGo, "Create Canvas");

            if (Object.FindAnyObjectByType<EventSystem>() == null)
            {
#if ENABLE_INPUT_SYSTEM
                var eventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
#else
                var eventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
#endif
                Undo.RegisterCreatedObjectUndo(eventSystem, "Create EventSystem");
            }

            return canvasGo;
        }
    }
}
