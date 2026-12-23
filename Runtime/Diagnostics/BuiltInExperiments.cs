using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace BIG.Unity.Diagnostics
{
    /// <summary> Experiments that work with every render pipeline. </summary>
    internal static class BuiltInExperiments
    {
        private const int MAX_SHADERS = 8; // Each one costs the developer ~2 seconds of standing still.

        public static IEnumerable<PerformanceExperiment> Create()
        {
            // Lights.
            Light[] lights = Find<Light>().Where(light => light.isActiveAndEnabled).ToArray();
            Light[] localLights = lights.Where(light => light.type != LightType.Directional).ToArray();
            Light[] shadows = lights.Where(light => light.shadows != LightShadows.None).ToArray();
            Light[] localShadows = localLights.Where(light => light.shadows != LightShadows.None).ToArray();
            Light[] softShadows = lights.Where(light => light.shadows == LightShadows.Soft).ToArray();

            // Through the lights, not the pipeline: since Unity 7 URP ignores the shadow distance set on its asset.
            if (shadows.Length > 0)
                yield return new PerformanceExperiment($"All shadows off ({shadows.Length} lights)",
                    () => PerformanceExperiment.Override(shadows, l => l.shadows, (l, v) => l.shadows = v, LightShadows.None),
                    "Shorter shadow distance, fewer cascades, smaller shadow maps, fewer shadow casters.");
            if (localShadows.Length > 0)
                yield return new PerformanceExperiment($"Point / spot shadows off ({localShadows.Length} lights)",
                    () => PerformanceExperiment.Override(localShadows, l => l.shadows, (l, v) => l.shadows = v, LightShadows.None),
                    "A point light renders its shadows 6 times — use spots, fewer shadow casters or a smaller range.");
            if (softShadows.Length > 0)
                yield return new PerformanceExperiment($"Soft shadows -> hard ({softShadows.Length} lights)",
                    () => PerformanceExperiment.Override(softShadows, l => l.shadows, (l, v) => l.shadows = v, LightShadows.Hard),
                    "Lower the soft shadow quality (pipeline asset or per light).");
            if (localLights.Length > 0)
                yield return new PerformanceExperiment($"Point / spot lights off ({localLights.Length})",
                    () => PerformanceExperiment.Override(localLights, l => l.enabled, (l, v) => l.enabled = v, false),
                    "Fewer or smaller realtime lights, or bake the static ones.");

            // Cameras.
            Camera[] cameras = Camera.allCameras;
            Camera[] offscreen = cameras.Where(camera => camera.targetTexture != null).ToArray();
            if (offscreen.Length > 0)
                yield return new PerformanceExperiment($"Off-screen cameras off ({offscreen.Length})",
                    () => PerformanceExperiment.Override(offscreen, c => c.enabled, (c, v) => c.enabled = v, false),
                    "Render them less often, smaller, or only while their texture is visible.");
            if (Find<ReflectionProbe>().Any(probe => probe.isActiveAndEnabled && probe.mode == ReflectionProbeMode.Realtime &&
                                                     probe.refreshMode != ReflectionProbeRefreshMode.OnAwake))
                yield return new PerformanceExperiment("Realtime reflection probes off", () =>
                {
                    bool previous = QualitySettings.realtimeReflectionProbes;
                    QualitySettings.realtimeReflectionProbes = false;
                    return () => QualitySettings.realtimeReflectionProbes = previous;
                }, "Bake the probes or refresh them from code.");

            // UI.
            Canvas[] canvases = Find<Canvas>()
                .Where(canvas => canvas.isActiveAndEnabled && canvas.isRootCanvas && canvas.renderMode != RenderMode.WorldSpace).ToArray();
            if (canvases.Length > 0)
                yield return new PerformanceExperiment($"UI canvases off ({canvases.Length})",
                    () => PerformanceExperiment.Override(canvases, c => c.enabled, (c, v) => c.enabled = v, false),
                    "Look for canvases rebuilt every frame and big transparent images.");

            // Materials: everything drawn with one shader hidden at once. Transparent ones first — fog, glass and particles
            // are the usual suspects — then by the number of renderers.
            var shaders = Find<Renderer>()
                .Where(renderer => renderer.enabled && renderer.isVisible && !renderer.forceRenderingOff && renderer.sharedMaterial != null)
                .GroupBy(renderer => renderer.sharedMaterial.shader)
                .OrderByDescending(group => group.Any(renderer => renderer.sharedMaterial.renderQueue > (int)RenderQueue.GeometryLast))
                .ThenByDescending(group => group.Count())
                .Take(MAX_SHADERS);
            foreach (var group in shaders)
            {
                Renderer[] renderers = group.ToArray();
                yield return new PerformanceExperiment($"Hide shader '{group.Key.name}' ({renderers.Length} renderers)",
                    () => PerformanceExperiment.Override(renderers, r => r.forceRenderingOff, (r, v) => r.forceRenderingOff = v, true),
                    "Simplify the shader / its quality settings, or cover fewer pixels with it.");
            }

            // What is left when the cameras draw nothing: scripts, physics, UI and full-screen effects.
            yield return new PerformanceExperiment("Whole world hidden (cameras cull everything)",
                () => PerformanceExperiment.Override(cameras, c => c.cullingMask, (c, v) => c.cullingMask = v, 0),
                "The total cost of drawing the scene; the rest is scripts, physics, UI and full-screen effects.");
        }

        private static T[] Find<T>() where T : Object => Object.FindObjectsByType<T>();
    }
}
