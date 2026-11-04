using UnityEngine;

namespace BIG.Unity
{
    /// <summary> Audio level helpers: RMS, decibels and a 0..1 scale suitable for UI meters and gameplay. </summary>
    public static class AudioLevel
    {
        /// <summary> Bottom of the normalized scale — everything quieter reads as 0. </summary>
        public const float MIN_DECIBELS = -60f;
        private const float SILENCE_DECIBELS = -120f;
        private const int OUTPUT_WINDOW = 256;

        private static readonly float[] OUTPUT_BUFFER = new float[OUTPUT_WINDOW];

        public static float Rms(float[] samples)
        {
            float sum = 0f;
            for (int i = 0; i < samples.Length; i++)
                sum += samples[i] * samples[i];

            return samples.Length == 0 ? 0f : Mathf.Sqrt(sum / samples.Length);
        }

        public static float ToDecibels(float rms) => rms <= 1e-6f ? SILENCE_DECIBELS : 20f * Mathf.Log10(rms);

        /// <summary> RMS → 0..1 on a <see cref="MIN_DECIBELS"/>..0 dB scale (perceptually even, unlike raw RMS). </summary>
        public static float Normalize(float rms) => Mathf.InverseLerp(MIN_DECIBELS, 0f, ToDecibels(rms));

        /// <summary> Current 0..1 output level of a playing source (works for streamed clips too). </summary>
        public static float GetLevel(this AudioSource source)
        {
            source.GetOutputData(OUTPUT_BUFFER, 0);
            return Normalize(Rms(OUTPUT_BUFFER));
        }
    }
}
