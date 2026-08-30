namespace BIG.Unity.Editor.Toolbar
{
    public static class ToolbarUtility
    {
        /// <summary>
        /// This function focuses the Project Browser and Inspector windows in the Unity Editor.
        /// It is useful when you want to ensure that these windows are visible and active,
        /// especially after performing actions that may change the selection of assets in the Project Browser.
        /// </summary>
        public static void SelectProjectBrowserAndInspectorForAssetSelection()
        {
            var editorAssembly = typeof(UnityEditor.Editor).Assembly;
            var projectBrowserType = editorAssembly.GetType("UnityEditor.ProjectBrowser");
            var inspectorType = editorAssembly.GetType("UnityEditor.InspectorWindow");
            if (inspectorType != null) UnityEditor.EditorWindow.FocusWindowIfItsOpen(inspectorType);
            if (projectBrowserType != null) UnityEditor.EditorWindow.FocusWindowIfItsOpen(projectBrowserType);
        }
    }
}
