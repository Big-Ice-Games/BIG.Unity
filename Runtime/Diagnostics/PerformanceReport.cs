using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BIG.Unity.Diagnostics
{
    /// <summary> What one <see cref="PerformanceExperiment"/> changed, against the baselines measured right before and after it. </summary>
    public sealed class ExperimentResult
    {
        private const double MIN_NOISE_MS = 0.3d;
        private const double MIN_NOISE_FRACTION = 0.03d;

        public PerformanceExperiment Experiment { get; }
        public PerformanceSample Sample { get; }
        public double BaselineMs { get; }
        /// <summary> Frame time saved; negative = it got slower. </summary>
        public double SavedMs { get; }
        /// <summary> GPU time saved; 0 when the GPU time isn't reported. </summary>
        public double SavedGpuMs { get; }
        /// <summary> Differences below this mean nothing: the baseline itself moved that much. </summary>
        public double NoiseMs { get; }

        public bool HasEffect => Math.Abs(SavedMs) > NoiseMs;
        public double SavedFraction => SavedMs / BaselineMs;

        public ExperimentResult(PerformanceExperiment experiment, PerformanceSample before, PerformanceSample sample, PerformanceSample after)
        {
            Experiment = experiment;
            Sample = sample;
            BaselineMs = (before.MedianMs + after.MedianMs) * 0.5d;
            SavedMs = BaselineMs - sample.MedianMs;
            if (before.GpuMs > 0d && sample.GpuMs > 0d && after.GpuMs > 0d)
                SavedGpuMs = (before.GpuMs + after.GpuMs) * 0.5d - sample.GpuMs;
            NoiseMs = Math.Max(Math.Abs(before.MedianMs - after.MedianMs), Math.Max(MIN_NOISE_MS, BaselineMs * MIN_NOISE_FRACTION));
        }
    }

    /// <summary> Outcome of a <see cref="PerformanceCapture"/>: the verdict, the ranking and the numbers behind them. </summary>
    public sealed class PerformanceReport
    {
        // Same thresholds as the bottleneck view of the render pipelines' Rendering Debugger.
        private const double NEAR_FULL_FRAME = 0.8d;
        private const double PRESENT_WAIT_MS = 0.5d;
        private const double PIXEL_COST_FRACTION = 0.25d; // Saved by the resolution test: from here on pixels are the problem.

        private readonly List<ExperimentResult> _results = new List<ExperimentResult>();

        /// <summary> The game as it was, with its own frame cap. </summary>
        public PerformanceSample AsIs { get; internal set; }
        /// <summary> The same without vsync and frame cap — what the experiments are compared with. </summary>
        public PerformanceSample Uncapped { get; internal set; }
        public IReadOnlyList<ExperimentResult> Results => _results;
        /// <summary> Machine, resolution, quality settings, counters: "name: value" lines. </summary>
        public List<string> Environment { get; } = new List<string>();
        /// <summary> Reasons to trust the numbers less. </summary>
        public List<string> Warnings { get; } = new List<string>();
        /// <summary> Where the text version was written. </summary>
        public string FilePath { get; internal set; } = "";

        /// <summary> Everything that measurably helps, the most expensive first. </summary>
        public IEnumerable<ExperimentResult> Ranking =>
            _results.Where(result => result.HasEffect && result.SavedMs > 0d).OrderByDescending(result => result.SavedMs);

        internal void Add(ExperimentResult result) => _results.Add(result);

        /// <summary> What limits the frame rate, in a sentence or two. </summary>
        public string Verdict => Uncapped.MedianMs < AsIs.MedianMs * NEAR_FULL_FRAME
            ? $"Held back by VSync / the frame cap: {Fps(AsIs)} FPS with it, {Fps(Uncapped)} without. Without it: {Bottleneck()}"
            : Bottleneck();

        private string Bottleneck()
        {
            ExperimentResult resolution = _results.FirstOrDefault(result => result.Experiment.IsResolution);
            bool pixelCost = resolution != null && resolution.HasEffect && resolution.SavedFraction > PIXEL_COST_FRACTION;
            string pixels = resolution == null ? ""
                : pixelCost ? " The cost is mostly per pixel: resolution and full-screen effects."
                : " Resolution matters little.";

            if (Uncapped.HasCpuGpuSplit)
            {
                double nearFull = Uncapped.MedianMs * NEAR_FULL_FRAME;
                bool gpu = Uncapped.GpuMs > nearFull;
                bool main = Uncapped.CpuMainMs > nearFull;
                bool render = Uncapped.CpuRenderMs > nearFull;

                if (gpu && !main && !render) return "GPU-bound." + pixels;
                if (!gpu && main) return "CPU-bound: main thread (scripts, physics, animation, culling)." + pixels;
                if (!gpu && render) return "CPU-bound: render thread (too many draw calls / state changes)." + pixels;
                if (!gpu && Uncapped.PresentWaitMs > PRESENT_WAIT_MS)
                    return "Waiting for the display (driver vsync or an external frame limiter).";
                // All near the full frame: one waits for the other. Fewer pixels only help the GPU, so they tell which.
                if (pixelCost) return "GPU-bound (the CPU waits for it)." + pixels;
                return "CPU and GPU are both busy — neither alone is the limit." + pixels;
            }

            // No CPU / GPU times: only the GPU draws pixels, so the resolution test still tells.
            if (resolution == null) return "Unknown: no CPU / GPU times and no resolution test for this render pipeline.";
            return (pixelCost
                ? "GPU-bound (judged by the resolution test)."
                : "CPU-bound, or GPU work independent of resolution (shadows, geometry).") + pixels;
        }

        public string ToText()
        {
            var text = new StringBuilder();
            text.AppendLine("BIG performance capture").AppendLine();
            text.AppendLine("VERDICT: " + Verdict);
            foreach (string warning in Warnings) text.AppendLine("WARNING: " + warning);

            text.AppendLine().AppendLine("FRAME TIMES");
            AppendSample(text, "as is", AsIs);
            AppendSample(text, "uncapped", Uncapped);

            text.AppendLine().AppendLine("WHAT IT COSTS (change of the frame time in each experiment)");
            foreach (ExperimentResult result in _results.OrderByDescending(result => result.SavedMs))
            {
                string gpu = result.SavedGpuMs != 0d ? $", GPU {Signed(-result.SavedGpuMs)} ms" : "";
                string note = result.HasEffect ? "" : "   [within noise]";
                text.AppendLine($"  {Signed(-result.SavedMs),7} ms  {Signed(-result.SavedFraction * 100d, "0"),4}%  {result.Experiment.Name}" +
                                $"  ({Number(1000d / result.BaselineMs, "0")} -> {Fps(result.Sample)} FPS{gpu}, noise {Number(result.NoiseMs)} ms){note}");
                if (result.HasEffect && result.SavedMs > 0d && result.Experiment.Hint.Length > 0)
                    text.AppendLine("                    -> " + result.Experiment.Hint);
            }
            text.AppendLine("  Savings overlap (hiding the world also hides its shadows) — don't add them up.");

            text.AppendLine().AppendLine("ENVIRONMENT");
            foreach (string line in Environment) text.AppendLine("  " + line);
            return text.ToString();
        }

        private static void AppendSample(StringBuilder text, string name, PerformanceSample sample)
        {
            text.Append($"  {name,-9} {Fps(sample)} FPS, median {Number(sample.MedianMs)} ms, average {Number(sample.AverageMs)} ms, " +
                        $"slowest 1% {Number(sample.Slowest1PercentMs)} ms, worst {Number(sample.WorstMs)} ms, {sample.Frames} frames");
            text.AppendLine(sample.HasCpuGpuSplit
                ? $"; GPU {Number(sample.GpuMs)} ms, CPU main {Number(sample.CpuMainMs)} ms, CPU render {Number(sample.CpuRenderMs)} ms, " +
                  $"present wait {Number(sample.PresentWaitMs)} ms"
                : "; CPU / GPU times not reported");
        }

        private static string Fps(PerformanceSample sample) => Number(sample.Fps, "0");
        private static string Signed(double value, string format = "0.0") => (value > 0d ? "+" : "") + Number(value, format);
        internal static string Number(double value, string format = "0.0") => value.ToString(format, CultureInfo.InvariantCulture);
    }
}
