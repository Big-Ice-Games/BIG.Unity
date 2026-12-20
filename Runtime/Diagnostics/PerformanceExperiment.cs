using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BIG.Unity.Diagnostics
{
    /// <summary>
    /// One A/B test of a <see cref="PerformanceCapture"/>: switch something off (or down), measure, switch it back.
    /// The frame time it saves is what that thing costs — no profiler markers needed, so it works in release builds.
    /// </summary>
    public sealed class PerformanceExperiment
    {
        /// <summary> What is changed, as shown in the report: "Shadows off". </summary>
        public string Name { get; }

        /// <summary> What to do when it turns out expensive. </summary>
        public string Hint { get; }

        /// <summary> Only changes the number of rendered pixels — its result tells pixel cost from everything else. </summary>
        public bool IsResolution { get; }

        private readonly Func<Action> _apply;

        /// <param name="name"> What is changed: "Shadows off". </param>
        /// <param name="apply"> Makes the change and returns the action that undoes it. </param>
        /// <param name="hint"> What to do when it turns out expensive. </param>
        /// <param name="isResolution"> True when it only changes the number of rendered pixels. </param>
        public PerformanceExperiment(string name, Func<Action> apply, string hint = "", bool isResolution = false)
        {
            Name = name;
            Hint = hint;
            IsResolution = isResolution;
            _apply = apply;
        }

        internal Action Apply() => _apply();

        /// <summary>
        /// Sets a property on many objects and returns the undo. Objects destroyed in the meantime (despawned items, an
        /// unloaded scene) are skipped.
        /// </summary>
        public static Action Override<T, TValue>(IEnumerable<T> targets, Func<T, TValue> get, Action<T, TValue> set, TValue value)
            where T : Object
        {
            var previous = new List<(T Target, TValue Value)>();
            foreach (T target in targets)
            {
                if (target == null) continue;
                previous.Add((target, get(target)));
                set(target, value);
            }

            return () =>
            {
                foreach (var (target, old) in previous)
                    if (target != null) set(target, old);
            };
        }
    }

    /// <summary>
    /// Where a capture takes its experiments from. A source runs when a capture starts and returns what makes sense right
    /// now. The built-in ones cover lights, cameras, UI and shaders; URP adds its own; a game can add anything:
    /// <code>
    /// [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    /// private static void Register() => PerformanceExperiments.Register(() => new[] { new PerformanceExperiment(...) });
    /// </code>
    /// </summary>
    public static class PerformanceExperiments
    {
        private static readonly List<Func<IEnumerable<PerformanceExperiment>>> Sources = new List<Func<IEnumerable<PerformanceExperiment>>>();

        public static void Register(Func<IEnumerable<PerformanceExperiment>> source) => Sources.Add(source);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Sources.Clear(); // Domain reload off in the editor.

        internal static List<PerformanceExperiment> Collect()
        {
            var experiments = new List<PerformanceExperiment>();
            foreach (var source in Sources) experiments.AddRange(source());
            experiments.AddRange(BuiltInExperiments.Create());
            return experiments;
        }
    }
}
