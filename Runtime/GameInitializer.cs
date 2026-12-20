using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace BIG.Unity
{
    #if UNITY_EDITOR
    [UnityEditor.InitializeOnLoad]
    public static class DefineInitializer
    {
        private const string BIG_WORKBOOK = "BIG_WORKBOOK";

        static DefineInitializer()
        {
            GameInitializer.AssertProjectStructure();

            try
            {
                var settings = GameInitializer.GetSettings();
                if (settings == null)
                    AddDefineIfMissing(BIG_WORKBOOK);
            }
            catch
            {
                // Ignore.
            }

            // Dev-time safety net: warn about caches that Cache.Clear() would silently miss.
            foreach (var missing in Cache.ValidateCoverage())
                Debug.LogWarning($"[BIG] Type '{missing}' exposes ClearCache() but is not registered in BIG.Cache — Cache.Clear() will miss it.");
        }
        
        private static void AddDefineIfMissing(string define)
        {
            var targetGroup = UnityEditor.EditorUserBuildSettings.selectedBuildTargetGroup;
            var nameBuildTarget = UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(targetGroup);
            string defines = UnityEditor.PlayerSettings.GetScriptingDefineSymbols(nameBuildTarget);

            if (!defines.Contains(define))
            {
                if (!string.IsNullOrEmpty(defines))
                    defines += ";" + define;
                else
                    defines = define;

                UnityEditor.PlayerSettings.SetScriptingDefineSymbols(nameBuildTarget, defines);
                Debug.Log($"[BIG] Added scripting define symbol: {define}");
            }
        }
        
        private static void RemoveDefineIfExists(string define)
        {
            var targetGroup = UnityEditor.EditorUserBuildSettings.selectedBuildTargetGroup;
            var namedBuildTarget = UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(targetGroup);
            string defines = UnityEditor.PlayerSettings.GetScriptingDefineSymbols(namedBuildTarget);

            var defineList = defines.Split(';').ToList();

            if (defineList.Contains(define))
            {
                defineList.Remove(define);
                string newDefines = string.Join(";", defineList);
                UnityEditor.PlayerSettings.SetScriptingDefineSymbols(namedBuildTarget, newDefines);

                Debug.Log($"[BIG] Removed scripting define symbol: {define}");
            }
        }
    }
    #endif
    
    [JetBrains.Annotations.UsedImplicitly]
    internal sealed class GameInitializer
    {
        private const uint DEFAULT_STEAM_APP_ID = 480; // Valve's "Spacewar" test app: works with any account. (Was 440 — Team Fortress 2.)
        private const string DEFAULT_DICTIONARY_EXAMPLE = "1rWbQgslF4K0RKB128MmoDhHlKUQbvL7MD08AdN2twAc";
        
        /// <summary>
        /// Create default <see cref="BIG.ILogger"/> implementation for Unity (<see cref="UnityLogger"/>).
        /// Register all assembly modules defined in Resources/Modules folder.
        /// On Editor and Standalone platforms also run standalone registration — all types marked with [Register] attribute.
        /// NOTE: on mobile (IL2CPP) standalone registration is disabled, so every dependency (including MainThreadActionsQueue)
        /// must be registered by an assembly module.
        /// Call <see cref="AfterDependenciesInitialization"/> at the end.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InitDependencies()
        {
            // Fresh session start — critical when domain reload is disabled in editor, otherwise statics survive between play sessions.
            Cache.Clear();  // Metadata caches (safe anytime, repopulate lazily).
            Events.Clear(); // STATE reset: drops stale subscribers from the previous play session (deliberate bootstrap-only step).
            #if UNITY_EDITOR
            AssertProjectStructure();
            #endif
            
            Application.quitting += OnQuit;

            var modules = LoadAllAssemblyModules();

            God.Ask()
                .WithLogger(new UnityLogger())
                .WithAssemblyModules(modules)
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || UNITY_STANDALONE_OSX || UNITY_STANDALONE_LINUX
                .WithStandaloneRegistration()
#endif
                .CreateWorld();

            AfterDependenciesInitialization();
        }

        private static List<IAssemblyModule> LoadAllAssemblyModules()
        {
            // Resources.LoadAll actually loads the assets from disk — FindObjectsOfTypeAll sees only already-loaded ones,
            // which at BeforeSceneLoad would silently return an empty list.
            // Sorting is not needed here: God.WithAssemblyModules orders by priority itself.
            return Resources.LoadAll<ScriptableObject>("Modules").OfType<IAssemblyModule>().ToList();
        }

#if UNITY_EDITOR
        /// <summary>
        /// It creates Resources and Resources/Modules folders if they don't exist.
        /// Creates <see cref="Settings"/> asset and the base <see cref="BigUnityAssemblyModule"/> asset
        /// (the module carries plugin registrations to platforms where standalone [Register] scan is unavailable).
        /// </summary>
        internal static void AssertProjectStructure()
        {
            string resourcesPath = "Assets/Resources";

            if (!UnityEditor.AssetDatabase.IsValidFolder(resourcesPath))
                UnityEditor.AssetDatabase.CreateFolder("Assets", "Resources");

            if (!UnityEditor.AssetDatabase.IsValidFolder("Assets/Resources/Modules"))
                UnityEditor.AssetDatabase.CreateFolder("Assets/Resources", "Modules");

            string settingsPath = "Assets/Resources/Settings.asset";

            if (AssertFileInPath(settingsPath, out Settings settings))
            {
                settings.SteamAppId = DEFAULT_STEAM_APP_ID;
                settings.GoogleWorkbookDictionaryId = DEFAULT_DICTIONARY_EXAMPLE;
                UnityEditor.EditorUtility.SetDirty(settings);
                UnityEditor.AssetDatabase.SaveAssetIfDirty(settings);
            }

            AssertFileInPath("Assets/Resources/Modules/BigUnityAssemblyModule.asset", out BigUnityAssemblyModule _);
        }

        private static bool AssertFileInPath<T>(string path, out T instance) where T : ScriptableObject
        {
            if (!File.Exists(path))
            {
                instance = ScriptableObject.CreateInstance<T>();
                UnityEditor.AssetDatabase.CreateAsset(instance, path);
                UnityEditor.AssetDatabase.SaveAssets();
                return true;
            }

            instance = null;
            return false;
        }
        #endif
        
        internal static Settings GetSettings()
        {
            return Resources.Load<Settings>("Settings");
        }

        /// <summary>
        /// Creates [BIG] GameObject with <see cref="MainThreadActionsExecutor"/> component on it and don't destroy it on load.
        /// </summary>
        private static void AfterDependenciesInitialization()
        {
            var emptyGameObject = new GameObject("[BIG]");
            emptyGameObject.AddComponent<DontDestroyOnLoad>();
            emptyGameObject.AddComponent<MainThreadActionsExecutor>();
        }
        
        private static void OnQuit()
        {
            Application.quitting -= OnQuit;
            God.Dispose();
        }
    }
}
