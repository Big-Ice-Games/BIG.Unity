using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Scripting;

[assembly: AlwaysLinkAssembly] // Nothing references this assembly — without it, builds would strip it.

namespace BIG.Unity.Diagnostics.Urp
{
    /// <summary> What the Universal Render Pipeline adds to a <see cref="PerformanceCapture"/>. </summary>
    internal static class UrpExperiments
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => PerformanceExperiments.Register(Create);

        private static IEnumerable<PerformanceExperiment> Create()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null) yield break; // The package is installed, but another pipeline renders.

            yield return new PerformanceExperiment("Half render scale (1/4 of the pixels)",
                () => Set(urp.renderScale, v => urp.renderScale = v, urp.renderScale * 0.5f),
                "Render below native resolution: render scale ~0.6-0.75 with FSR / STP upscaling, or a resolution option.", isResolution: true);

            if (urp.msaaSampleCount > 1)
                yield return new PerformanceExperiment($"MSAA {urp.msaaSampleCount}x off",
                    () => Set(urp.msaaSampleCount, v => urp.msaaSampleCount = v, 1),
                    "Use FXAA / SMAA / TAA on the camera instead.");

            if (urp.shadowDistance > 0f)
                yield return new PerformanceExperiment($"All shadows off (distance {urp.shadowDistance:0} m)",
                    () => Set(urp.shadowDistance, v => urp.shadowDistance = v, 0f),
                    "Shorter shadow distance, fewer cascades, smaller shadow maps, fewer shadow casters.");

            if (urp.supportsCameraOpaqueTexture)
                yield return new PerformanceExperiment("Opaque texture off",
                    () => Set(true, v => urp.supportsCameraOpaqueTexture = v, false),
                    "Turn it off in the pipeline asset unless a shader samples the scene color (refraction, distortion).");

            Camera[] cameras = Camera.allCameras.Where(camera => camera.targetTexture == null).ToArray();

            UniversalAdditionalCameraData[] postProcessed = cameras
                .Select(camera => camera.GetUniversalAdditionalCameraData()).Where(data => data.renderPostProcessing).ToArray();
            if (postProcessed.Length > 0)
                yield return new PerformanceExperiment("Post-processing off",
                    () => PerformanceExperiment.Override(postProcessed, d => d.renderPostProcessing, (d, v) => d.renderPostProcessing = v, false),
                    "Check the volume: depth of field, motion blur and high quality bloom cost the most.");

            foreach (ScriptableRendererFeature feature in ActiveFeatures(urp, cameras))
                yield return new PerformanceExperiment($"Renderer feature '{feature.name}' off",
                    () => PerformanceExperiment.Override(new[] { feature }, f => f.isActive, (f, v) => f.SetActive(v), false),
                    "Lower its quality or downsample it — in the renderer asset, or in its Volume override (SSAO is driven by the volume).");
        }

        /// <summary> Features of the renderers the cameras really use. </summary>
        private static List<ScriptableRendererFeature> ActiveFeatures(UniversalRenderPipelineAsset urp, Camera[] cameras)
        {
            var used = new HashSet<ScriptableRenderer>(cameras.Select(camera => camera.GetUniversalAdditionalCameraData().scriptableRenderer));
            var features = new List<ScriptableRendererFeature>();
            for (int i = 0; i < urp.renderers.Length; i++)
                if (used.Contains(urp.renderers[i]))
                    features.AddRange(urp.rendererDataList[i].rendererFeatures.Where(feature => feature != null && feature.isActive)); // null: missing script
            return features;
        }

        private static Action Set<T>(T previous, Action<T> set, T value)
        {
            set(value);
            return () => set(previous);
        }
    }
}
