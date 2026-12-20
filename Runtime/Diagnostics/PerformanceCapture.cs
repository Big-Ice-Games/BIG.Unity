using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace BIG.Unity.Diagnostics
{
    /// <summary>
    /// Finds out why the game is slow, on the machine it's slow on: records a few seconds as they are, then runs every
    /// <see cref="PerformanceExperiment"/> between two baselines (so a laptop slowing down as it heats up doesn't look like
    /// a result) and writes a <see cref="PerformanceReport"/>. Stand still meanwhile — the view must stay the same.
    /// <para> Everything it changes is put back: when done, cancelled, when a scene unloads or play mode ends. </para>
    /// </summary>
    public sealed class PerformanceCapture : MonoBehaviour
    {
        private const float RECORD_SECONDS = 3f;
        private const float SETTLE_SECONDS = 0.35f;  // After a switch: render textures reallocate, GPU times arrive frames late.
        private const int SETTLE_FRAMES = 8;
        private const float MEASURE_SECONDS = 0.8f;
        private const int MEASURE_FRAMES = 15;
        private const float MOVED_DISTANCE = 0.25f;
        private const float MOVED_ANGLE = 3f;
        private const string FOLDER = "Performance";

        /// <summary> The capture in progress, null when none. </summary>
        public static PerformanceCapture Current { get; private set; }

        /// <summary> Result of the last finished capture, null before the first. </summary>
        public static PerformanceReport LastReport { get; private set; }

        /// <summary> Where reports are written. </summary>
        public static string Folder => Path.Combine(Application.persistentDataPath, FOLDER);

        /// <summary> 0..1 </summary>
        public float Progress { get; private set; }
        /// <summary> What is being measured now. </summary>
        public string Status { get; private set; } = "";
        /// <summary> Estimate; longer when the game runs at a few FPS. </summary>
        public float SecondsLeft => _phasesLeft * (SETTLE_SECONDS + MEASURE_SECONDS);

        private readonly PerformanceSampler _sampler = new PerformanceSampler();
        private Action _undoExperiment;
        private Action _undoFrameCap;
        private int _phases, _phasesLeft;

        /// <summary> Starts a capture, or returns the one already running. </summary>
        public static PerformanceCapture Run()
        {
            if (Current != null) return Current;

            var go = new GameObject("BIG Performance Capture");
            DontDestroyOnLoad(go);
            Current = go.AddComponent<PerformanceCapture>();
            return Current;
        }

        /// <summary> Stops and puts everything back; no report. </summary>
        public void Cancel()
        {
            StopAllCoroutines();
            Finish();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() // Domain reload off in the editor.
        {
            Current = null;
            LastReport = null;
        }

        private void OnEnable() => SceneManager.sceneUnloaded += OnSceneUnloaded;

        private void Start() => StartCoroutine(Capture());

        private void OnDisable() // Also when play mode ends — pipeline settings are assets and would keep the change.
        {
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            Restore();
        }

        private void OnSceneUnloaded(Scene scene)
        {
            Debug.LogWarning($"[Performance] Capture cancelled: scene '{scene.name}' was unloaded.");
            Cancel();
        }

        private IEnumerator Capture()
        {
            var report = new PerformanceReport();
            List<PerformanceExperiment> experiments = PerformanceExperiments.Collect();
            _phases = _phasesLeft = experiments.Count * 2 + 1;

            using (var counters = new Counters())
            {
                Status = "Recording the game as it is";
                int collections = GC.CollectionCount(0);
                yield return Measure(RECORD_SECONDS);
                collections = GC.CollectionCount(0) - collections;
                report.AsIs = _sampler.ToSample();
                DescribeEnvironment(report);
                counters.AppendTo(report);
                report.Environment.Add($"GC collections while recording (~{RECORD_SECONDS:0} s): {collections}");
            }

            RemoveFrameCap();
            Pose view = View();
            bool moved = false;

            Status = "Baseline";
            yield return Measure(MEASURE_SECONDS);
            PerformanceSample before = report.Uncapped = _sampler.ToSample();
            PhaseDone();

            foreach (PerformanceExperiment experiment in experiments)
            {
                Status = experiment.Name;
                bool applied = TryApply(experiment, report);
                yield return Measure(MEASURE_SECONDS);
                PerformanceSample sample = _sampler.ToSample();
                UndoExperiment();
                PhaseDone();

                yield return Measure(MEASURE_SECONDS);
                PerformanceSample after = _sampler.ToSample();
                PhaseDone();

                if (applied) report.Add(new ExperimentResult(experiment, before, sample, after));
                before = after;

                Pose now = View();
                moved |= Vector3.Distance(view.position, now.position) > MOVED_DISTANCE ||
                         Quaternion.Angle(view.rotation, now.rotation) > MOVED_ANGLE;
            }

            if (moved) report.Warnings.Add("The camera moved during the capture — run it again standing still.");
            if (!report.Uncapped.HasCpuGpuSplit)
                report.Warnings.Add("No CPU / GPU times. In a build: enable Player Settings > Other Settings > Frame Timing Stats.");
            if (Application.isEditor)
                report.Warnings.Add("Captured in the editor, which adds its own cost — confirm in a build.");

            Save(report);
            LastReport = report;
            Finish();
        }

        /// <summary> Waits for the last change to settle, then samples. The result is in <see cref="_sampler"/>. </summary>
        private IEnumerator Measure(float seconds)
        {
            float elapsed = 0f;
            for (int frame = 0; frame < SETTLE_FRAMES || elapsed < SETTLE_SECONDS; frame++)
            {
                yield return null;
                elapsed += Time.unscaledDeltaTime;
            }

            _sampler.Clear();
            elapsed = 0f;
            while (_sampler.Frames < MEASURE_FRAMES || elapsed < seconds)
            {
                yield return null;
                _sampler.Tick();
                elapsed += Time.unscaledDeltaTime;
            }
        }

        private void PhaseDone()
        {
            _phasesLeft--;
            Progress = 1f - (float)_phasesLeft / _phases;
        }

        #region Changes and their undo

        /// <summary> A cap hides every saving: without it the frame takes as long as the work does. </summary>
        private void RemoveFrameCap()
        {
            int vSync = QualitySettings.vSyncCount, target = Application.targetFrameRate;
            _undoFrameCap = () =>
            {
                QualitySettings.vSyncCount = vSync;
                Application.targetFrameRate = target;
            };
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }

        /// <summary> A broken experiment (a game's own, say) is reported and skipped; the rest still run. </summary>
        private bool TryApply(PerformanceExperiment experiment, PerformanceReport report)
        {
            try
            {
                _undoExperiment = experiment.Apply();
                return true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                report.Warnings.Add($"Experiment '{experiment.Name}' failed: {e.Message}");
                return false;
            }
        }

        private void UndoExperiment()
        {
            Action undo = _undoExperiment;
            _undoExperiment = null;
            undo?.Invoke();
        }

        private void Restore()
        {
            Action undoFrameCap = _undoFrameCap;
            _undoFrameCap = null;
            undoFrameCap?.Invoke();
            UndoExperiment();
        }

        private void Finish()
        {
            Restore();
            Current = null;
            Destroy(gameObject);
        }

        #endregion

        #region Report

        /// <summary> Where the player looks from: the top camera that renders to the screen. </summary>
        private static Pose View()
        {
            Camera top = null;
            foreach (Camera candidate in Camera.allCameras)
                if (candidate.targetTexture == null && (top == null || candidate.depth > top.depth)) top = candidate;
            return top == null ? Pose.identity : new Pose(top.transform.position, top.transform.rotation);
        }

        private static void DescribeEnvironment(PerformanceReport report)
        {
            string build = Application.isEditor ? "editor" : Debug.isDebugBuild ? "development build" : "release build";
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            Pose view = View();

            report.Environment.Add($"Game: {Application.productName} {Application.version}, {build}, Unity {Application.unityVersion}");
            report.Environment.Add($"Scene: {SceneManager.GetActiveScene().name}, camera at {view.position}, looking {view.rotation.eulerAngles}");
            report.Environment.Add($"GPU: {SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsMemorySize} MB, {SystemInfo.graphicsDeviceType}");
            report.Environment.Add($"CPU: {SystemInfo.processorType}, {SystemInfo.processorCount} threads, RAM {SystemInfo.systemMemorySize} MB");
            report.Environment.Add($"Resolution: {Screen.width}x{Screen.height} " +
                                   $"({PerformanceReport.Number(Screen.width * (double)Screen.height / 1e6)} million pixels), {Screen.fullScreenMode}");
            report.Environment.Add($"Quality: {QualitySettings.names[QualitySettings.GetQualityLevel()]}, " +
                                   $"pipeline {(pipeline == null ? "built-in" : pipeline.name)}, vsync {QualitySettings.vSyncCount}, " +
                                   $"target frame rate {Application.targetFrameRate}");
            report.Environment.Add($"Battery: {SystemInfo.batteryStatus}"); // Laptops run the GPU much slower unplugged.
        }

        private static void Save(PerformanceReport report)
        {
            Directory.CreateDirectory(Folder);
            report.FilePath = Path.Combine(Folder, $"capture-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            string text = report.ToText();
            File.WriteAllText(report.FilePath, text);
            Debug.Log($"[Performance] {report.FilePath}\n{text}");
        }

        /// <summary> Unity's own counters; which of them exist depends on the kind of build. </summary>
        private sealed class Counters : IDisposable
        {
            private readonly List<(string Name, ProfilerRecorder Recorder)> _recorders = new List<(string, ProfilerRecorder)>();

            public Counters()
            {
                Add(ProfilerCategory.Render, "Draw Calls Count");
                Add(ProfilerCategory.Render, "SetPass Calls Count");
                Add(ProfilerCategory.Render, "Triangles Count");
                Add(ProfilerCategory.Render, "Shadow Casters Count");
                Add(ProfilerCategory.Memory, "GC Allocated In Frame");
                Add(ProfilerCategory.Memory, "GC Used Memory");
            }

            private void Add(ProfilerCategory category, string name) => _recorders.Add((name, ProfilerRecorder.StartNew(category, name)));

            public void AppendTo(PerformanceReport report)
            {
                foreach (var (name, recorder) in _recorders)
                    if (recorder.Valid) report.Environment.Add($"{name}: {recorder.LastValue}");
            }

            public void Dispose()
            {
                foreach (var (_, recorder) in _recorders) recorder.Dispose();
            }
        }

        #endregion
    }
}
