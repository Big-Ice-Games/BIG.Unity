using System;
using System.Collections.Generic;
using UnityEngine;

namespace BIG.Unity
{
    /// <summary> How the local player's microphone is gated. </summary>
    public enum MicrophoneMode
    {
        /// <summary> Always transmitting (voice activity detection, if any, is up to the consumer). </summary>
        Open,
        /// <summary> Transmitting only while <see cref="MicrophoneInput.PushToTalkPressed"/> is true. </summary>
        PushToTalk,
        /// <summary> Microphone is not recorded at all. </summary>
        Off
    }

    public class MicrophoneUserDataKeysProvider : IUserDataKeysProvider
    {
        public string Name => "Microphone";
        public static UserDataKey Device => new UserDataKey("MicrophoneDevice");
        public static UserDataKey Mode => new UserDataKey("MicrophoneMode");
        public static UserDataKey Gain => new UserDataKey("MicrophoneGain");
    }

    /// <summary>
    /// The ONLY owner of the microphone device in the game. Unity can record a device just once at a time,
    /// so every consumer (voice chat, settings level meter...) goes through this service instead of calling
    /// <see cref="Microphone.Start"/> itself.
    /// <para>
    /// Consumers open a <see cref="MicrophoneReader"/> — each reader has its own read cursor over the shared
    /// recording. The device records only while at least one reader is open and <see cref="Mode"/> is not
    /// <see cref="MicrophoneMode.Off"/>.
    /// </para>
    /// Device, mode and gain are persisted through <see cref="IUserData"/>.
    /// </summary>
    [Register(true)]
    public sealed class MicrophoneInput : IDisposable
    {
        /// <summary> Empty device name = system default microphone. </summary>
        public const string DEFAULT_DEVICE = "";
        public const float MAX_GAIN = 4f;

        private const int PREFERRED_SAMPLE_RATE = 48000;
        private const int CLIP_LENGTH_SECONDS = 1;
        private const int LEVEL_WINDOW_MS = 50;

        private readonly IUserData _userData;
        private readonly List<MicrophoneReader> _readers = new List<MicrophoneReader>();

        private AudioClip _clip;
        private string _recordingDevice; // null = Unity's default device.
        private float[] _levelBuffer;
        private bool _missingDeviceLogged;

        /// <summary> Selected device name, <see cref="DEFAULT_DEVICE"/> for the system default. </summary>
        public string Device { get; private set; }
        public MicrophoneMode Mode { get; private set; }
        /// <summary> Linear input gain applied to everything readers get (1 = unchanged). </summary>
        public float Gain { get; private set; }

        /// <summary> Set it from game input when the player holds the push-to-talk key. </summary>
        public bool PushToTalkPressed { get; set; }

        /// <summary> True when the player intends to be heard right now (mode + push-to-talk). </summary>
        public bool IsTransmitting => IsRecording && (Mode == MicrophoneMode.Open || (Mode == MicrophoneMode.PushToTalk && PushToTalkPressed));

        public bool IsRecording => _clip != null;

        /// <summary> Sample rate of the current recording (mono). 0 when not recording. </summary>
        public int SampleRate => _clip != null ? _clip.frequency : 0;

        /// <summary> Increments every time the recording (re)starts — readers resync their cursor on change. </summary>
        public int Epoch { get; private set; }

        /// <summary> Raised when device, mode, gain or recording state changes. </summary>
        public event Action Changed;

        public static string[] AvailableDevices => Microphone.devices;

        public MicrophoneInput(IUserData userData)
        {
            _userData = userData;
            Device = _userData.GetString(MicrophoneUserDataKeysProvider.Device, DEFAULT_DEVICE);
            Mode = _userData.GetEnum(MicrophoneUserDataKeysProvider.Mode, MicrophoneMode.Open);
            Gain = _userData.GetFloat(MicrophoneUserDataKeysProvider.Gain, 1f);
        }

        public void SetDevice(string device)
        {
            device ??= DEFAULT_DEVICE;
            if (device == Device) return;

            Device = device;
            _userData.Set(MicrophoneUserDataKeysProvider.Device, device);

            if (IsRecording)
            {
                StopRecording();
                StartRecording();
            }

            Changed?.Invoke();
        }

        public void SetMode(MicrophoneMode mode)
        {
            if (mode == Mode) return;

            Mode = mode;
            _userData.Set(MicrophoneUserDataKeysProvider.Mode, mode.ToString());
            UpdateRecording();
            Changed?.Invoke();
        }

        public void SetGain(float gain)
        {
            gain = Mathf.Clamp(gain, 0f, MAX_GAIN);
            if (Mathf.Approximately(gain, Gain)) return;

            Gain = gain;
            _userData.Set(MicrophoneUserDataKeysProvider.Gain, gain);
            Changed?.Invoke();
        }

        /// <summary> Cycles Open → PushToTalk → Off → Open (handy for a single settings button). </summary>
        public void CycleMode() => SetMode((MicrophoneMode)(((int)Mode + 1) % 3));

        /// <summary>
        /// Opens a reader with its own cursor. Keeps the device recording until the reader is disposed.
        /// </summary>
        public MicrophoneReader OpenReader()
        {
            var reader = new MicrophoneReader(this);
            _readers.Add(reader);
            UpdateRecording();
            return reader;
        }

        /// <summary>
        /// Current input level 0..1 (RMS of the last ~50 ms on a -60..0 dB scale, gain applied).
        /// Needs an open reader — otherwise nothing is recorded and the level is 0.
        /// </summary>
        public float GetLevel()
        {
            if (!EnsureRecordingHealthy()) return 0f;

            int start = Microphone.GetPosition(_recordingDevice) - _levelBuffer.Length;
            if (start < 0) start += _clip.samples;

            _clip.GetData(_levelBuffer, start); // Wraps around the looping clip on its own.
            return AudioLevel.Normalize(AudioLevel.Rms(_levelBuffer) * Gain);
        }

        internal void CloseReader(MicrophoneReader reader)
        {
            if (_readers.Remove(reader))
                UpdateRecording();
        }

        internal bool Read(MicrophoneReader reader, float[] frame)
        {
            if (!EnsureRecordingHealthy()) return false;

            int position = Microphone.GetPosition(_recordingDevice);
            int samples = _clip.samples;

            if (reader.Epoch != Epoch)
            {
                // Fresh recording (start, device change, recovery) — begin from "now".
                reader.Epoch = Epoch;
                reader.Position = position;
                return false;
            }

            int available = position - reader.Position;
            if (available < 0) available += samples;

            // Consumer stalled for over half the ring buffer — drop the backlog instead of playing old audio.
            if (available > samples / 2)
            {
                reader.Position = position - frame.Length;
                if (reader.Position < 0) reader.Position += samples;
                available = frame.Length;
            }

            if (available < frame.Length) return false;

            _clip.GetData(frame, reader.Position);
            reader.Position = (reader.Position + frame.Length) % samples;

            if (!Mathf.Approximately(Gain, 1f))
            {
                for (int i = 0; i < frame.Length; i++)
                    frame[i] = Mathf.Clamp(frame[i] * Gain, -1f, 1f);
            }

            return true;
        }

        private void UpdateRecording()
        {
            bool shouldRecord = _readers.Count > 0 && Mode != MicrophoneMode.Off;

            if (shouldRecord && !IsRecording)
                StartRecording();
            else if (!shouldRecord && IsRecording)
                StopRecording();
        }

        private void StartRecording()
        {
            if (Microphone.devices.Length == 0)
            {
                if (!_missingDeviceLogged)
                {
                    _missingDeviceLogged = true;
                    this.Log("[Microphone] No microphone device found — voice input disabled.", LogLevel.Warning);
                }
                return;
            }

            _missingDeviceLogged = false;

            // Selected device unplugged / renamed → fall back to the default without overwriting the player's choice.
            _recordingDevice = Device != DEFAULT_DEVICE && Array.IndexOf(Microphone.devices, Device) >= 0 ? Device : null;

            Microphone.GetDeviceCaps(_recordingDevice, out int minFrequency, out int maxFrequency);
            int sampleRate = minFrequency == 0 && maxFrequency == 0
                ? PREFERRED_SAMPLE_RATE // 0/0 = device supports any rate.
                : Mathf.Clamp(PREFERRED_SAMPLE_RATE, minFrequency, maxFrequency);

            _clip = Microphone.Start(_recordingDevice, true, CLIP_LENGTH_SECONDS, sampleRate);
            if (_clip == null)
            {
                this.Log($"[Microphone] Failed to start recording '{_recordingDevice ?? "default"}'.", LogLevel.Error);
                return;
            }

            _levelBuffer = new float[sampleRate * LEVEL_WINDOW_MS / 1000];
            Epoch++;
            Changed?.Invoke();
        }

        private void StopRecording()
        {
            Microphone.End(_recordingDevice);
            UnityEngine.Object.Destroy(_clip);
            _clip = null;
            Changed?.Invoke();
        }

        /// <summary> Recovers from a device that stopped recording (unplugged headset). </summary>
        private bool EnsureRecordingHealthy()
        {
            if (!IsRecording) return false;
            if (Microphone.IsRecording(_recordingDevice)) return true;

            StopRecording();
            StartRecording();
            return IsRecording;
        }

        public void Dispose()
        {
            _readers.Clear();
            if (IsRecording)
                StopRecording();
        }
    }

    /// <summary>
    /// A consumer's own cursor over <see cref="MicrophoneInput"/>'s recording. Dispose it when done —
    /// the device stops recording once the last reader is closed.
    /// </summary>
    public sealed class MicrophoneReader : IDisposable
    {
        private MicrophoneInput _input;

        internal int Epoch = -1;
        internal int Position;

        internal MicrophoneReader(MicrophoneInput input) => _input = input;

        /// <summary> Sample rate of the recording (mono). Can change between frames — check <see cref="MicrophoneInput.Epoch"/>. </summary>
        public int SampleRate => _input.SampleRate;

        /// <summary>
        /// Fills the WHOLE frame with the next recorded samples (gain applied) and returns true,
        /// or returns false when not enough new audio is available yet. Call in a loop until false.
        /// Example: 20 ms frame = <c>SampleRate / 50</c> samples.
        /// </summary>
        public bool TryRead(float[] frame) => _input != null && _input.Read(this, frame);

        public void Dispose()
        {
            _input?.CloseReader(this);
            _input = null;
        }
    }
}
