#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Toolbars;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BIG.Unity.Editor.Toolbar.ToolbarElements
{
    static class ScenesDropdownToolbar
    {
        [MainToolbarElement("BIG/ScenesDropdown", defaultDockPosition = MainToolbarDockPosition.Right)]
        static MainToolbarElement Create()
        {
            return new MainToolbarDropdown(
                new MainToolbarContent("Scenes", "Switch active scene"),
                ShowMenu);
        }

        static void ShowMenu(Rect position)
        {
            var menu = new GenericMenu();
            foreach (var scene in EditorBuildSettings.scenes)
            {
                if (!scene.enabled) continue;
                var path = scene.path;
                var name = Path.GetFileNameWithoutExtension(path);
                bool isCurrent = name == SceneManager.GetActiveScene().name;
                menu.AddItem(new GUIContent(name), isCurrent, () =>
                {
                    if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                        EditorSceneManager.OpenScene(path);
                });
            }
            menu.DropDown(position);
        }
    }
}
#endif