using System.Collections.Generic;
using UnityEngine;

namespace BIG.Unity.Diagnostics
{
    /// <summary> Frame times of one measured stretch of frames, in milliseconds. </summary>
    public sealed class PerformanceSample
    {
        public int Frames { get; internal set; }
        /// <summary> Robust against single hitches — what experiments are compared by. </summary>
        public double MedianMs { get; internal set; }
        public double AverageMs { get; internal set; }
        /// <summary> Average of the slowest 1% of frames (at least one). </summary>
        public double Slowest1PercentMs { get; internal set; }
        public double WorstMs { get; internal set; }

        // Medians from FrameTimingManager; 0 = not reported (Player Settings > Frame Timing Stats is off, or no support).
        public double GpuMs { get; internal set; }
        public double CpuMainMs { get; internal set; }
        public double CpuRenderMs { get; internal set; }
        public double PresentWaitMs { get; internal set; }

        public bool HasCpuGpuSplit => GpuMs > 0d && CpuMainMs > 0d;
        public double Fps => MedianMs > 0d ? 1000d / MedianMs : 0d;
    }

    /// <summary> Collects frames into a <see cref="PerformanceSample"/>. </summary>
    internal sealed class PerformanceSampler
    {
        private const int CAPACITY = 1024;

        private readonly List<double> _frames = new List<double>(CAPACITY);
        private readonly List<double> _gpu = new List<double>(CAPACITY);
        private readonly List<double> _main = new List<double>(CAPACITY);
        private readonly List<double> _render = new List<double>(CAPACITY);
        private readonly List<double> _present = new List<double>(CAPACITY);
        private readonly FrameTiming[] _timing = new FrameTiming[1];

        public int Frames => _frames.Count;

        public void Clear()
        {
            _frames.Clear();
            _gpu.Clear();
            _main.Clear();
            _render.Clear();
            _present.Clear();
        }

        /// <summary> Once per frame. </summary>
        public void Tick()
        {
            _frames.Add(Time.unscaledDeltaTime * 1000d);

            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, _timing) == 0) return;
            if (_timing[0].gpuFrameTime > 0d) _gpu.Add(_timing[0].gpuFrameTime);
            if (_timing[0].cpuMainThreadFrameTime > 0d) _main.Add(_timing[0].cpuMainThreadFrameTime);
            _render.Add(_timing[0].cpuRenderThreadFrameTime);
            _present.Add(_timing[0].cpuMainThreadPresentWaitTime);
        }

        public PerformanceSample ToSample()
        {
            var sample = new PerformanceSample
            {
                Frames = _frames.Count,
                MedianMs = Median(_frames),
                GpuMs = Median(_gpu),
                CpuMainMs = Median(_main),
                CpuRenderMs = Median(_render),
                PresentWaitMs = Median(_present)
            };

            // _frames is sorted now (Median).
            double total = 0d, slowest = 0d;
            int slowCount = Mathf.Max(1, _frames.Count / 100);
            for (int i = 0; i < _frames.Count; i++)
            {
                total += _frames[i];
                if (i >= _frames.Count - slowCount) slowest += _frames[i];
            }
            sample.AverageMs = total / _frames.Count;
            sample.Slowest1PercentMs = slowest / slowCount;
            sample.WorstMs = _frames[_frames.Count - 1];
            return sample;
        }

        private static double Median(List<double> values)
        {
            if (values.Count == 0) return 0d;
            values.Sort();
            int middle = values.Count / 2;
            return values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) * 0.5d;
        }
    }
}
