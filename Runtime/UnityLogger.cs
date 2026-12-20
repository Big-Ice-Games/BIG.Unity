using System;
using UnityEngine;

namespace BIG.Unity
{
    public class UnityLogger : ILogger
    {
        public void Log(object sender,
            string message,
            LogLevel logLevel = LogLevel.Debug,
            bool withStackTrace = false,
            bool withTime = false)
        {
            string time = withTime ? $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]" : string.Empty;
            string formatted = $"{time}[{logLevel}] {sender} : {message}";
            if (withStackTrace)
                formatted += $"\n{StackTraceUtility.ExtractStackTrace()}";

            switch (logLevel)
            {
                case LogLevel.Editor:
#if UNITY_EDITOR
                    Debug.Log($"<color=cyan>{formatted}</color>");
#endif
                    break;
                case LogLevel.Debug:
                    if (Debug.isDebugBuild) // editor + development builds
                        Debug.Log(formatted);
                    break;
                case LogLevel.Warning:
                    Debug.LogWarning(formatted);
                    break;
                case LogLevel.Error:
                    Debug.LogError(formatted);
                    break;
                default:
                    Debug.Log($"<color=green>{formatted}</color>");
                    break;
            }
        }
    }
}
