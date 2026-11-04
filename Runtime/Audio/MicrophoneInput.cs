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
        /// <summary> Empty device name = Auto: the mic most likely to just work (see ResolveAutoDevice). </summary>
        public const string AUTO_DEVICE = "";
        public const float MAX_GAIN = 4f;

        private const int PREFERRED_SAMPLE_RATE = 48000;
        private const int CLIP_LENGTH_SECONDS = 1;
        private const int LEVEL_WINDOW_MS = 50;
        /// <summary> An open device that delivers no samples for this long is reopened. </summary>
        private const float STALL_SECONDS = 1.5f;
        /// <summary> How often Auto re-checks the output device (headset plugged in / switched). </summary>
        private const float ROUTING_CHECK_SECONDS = 3f;

        private readonly IUserData _userData;
        private readonly List<MicrophoneReader> _readers = new List<MicrophoneReader>();

        private AudioClip _clip;
        private string _recordingDevice; // Concrete device name — "default" is resolved, never null while recording.
        private float[] _levelBuffer;
        private bool _missingDeviceLogged;
        private int _lastPosition = -1;
        private float _lastDataTime;
        private float _nextRoutingCheck;

        /// <summary> Why the current device was chosen, e.g. "auto: mic of the output device (Headphones (WH-1000XM5))". </summary>
        public string AutoReason { get; private set; } = "";

        /// <summary>
        /// The game plays on a Bluetooth headset but records from ANOTHER mic. Headphones with speak-to-chat / talk-through
        /// (e.g. Sony WH-1000XM) then silence their playback while the player talks. Show a hint in audio settings:
        /// pick the headset's mic, or disable that feature in the headphones' app.
        /// </summary>
        public bool SpeakToChatRisk { get; private set; }

        /// <summary> Selected device name, <see cref="AUTO_DEVICE"/> for Auto. </summary>
        public string Device { get; private set; }
        public MicrophoneMode Mode { get; private set; }
        /// <summary> Linear input gain applied to everything readers get (1 = unchanged). </summary>
        public float Gain { get; private set; }

        /// <summary> Set it from game input when the player holds the push-to-talk key. </summary>
        public bool PushToTalkPressed { get; set; }

        /// <summary> True when the player intends to be heard right now (mode + push-to-talk). </summary>
        public bool IsTransmitting => IsRecording && (Mode == MicrophoneMode.Open || (Mode == MicrophoneMode.PushToTalk && PushToTalkPressed));

        public bool IsRecording => _clip != null;

        /// <summary> The device actually being recorded (default resolved to a concrete name), null when not recording. </summary>
        public string RecordingDevice => IsRecording ? _recordingDevice : null;

        /// <summary> Seconds since the device last delivered samples (diagnostics; a stalled device is reopened automatically). </summary>
        public float SecondsSinceData => IsRecording ? Time.unscaledTime - _lastDataTime : 0f;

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
            Device = _userData.GetString(MicrophoneUserDataKeysProvider.Device, AUTO_DEVICE);
            Mode = _userData.GetEnum(MicrophoneUserDataKeysProvider.Mode, MicrophoneMode.Open);
            Gain = _userData.GetFloat(MicrophoneUserDataKeysProvider.Gain, 1f);
        }

        public void SetDevice(string device)
        {
            device ??= AUTO_DEVICE;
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

            // Selected device unplugged / renamed → fall back to Auto without overwriting the player's choice.
            var output = AudioRouting.Read();
            if (Device != AUTO_DEVICE && Array.IndexOf(Microphone.devices, Device) >= 0)
            {
                _recordingDevice = Device;
                AutoReason = "selected by the player";
            }
            else
            {
                _recordingDevice = ResolveAutoDevice(output, out string reason);
                AutoReason = reason;
            }
            UpdateSpeakToChatRisk(output);
            _nextRoutingCheck = Time.unscaledTime + ROUTING_CHECK_SECONDS;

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
            _lastPosition = -1;
            _lastDataTime = Time.unscaledTime;
            this.Log($"[Microphone] Recording '{_recordingDevice}' at {sampleRate} Hz — {AutoReason}" +
                     (SpeakToChatRisk ? ". Output is a Bluetooth headset but the mic is another device: headphones with " +
                                        "speak-to-chat may silence the game while you talk." : "."));
            Epoch++;
            Changed?.Invoke();
        }

        /// <summary>
        /// Auto: the microphone most likely to just work, as a CONCRETE device (Unity's own default, null, is opaque):
        /// <list type="number">
        /// <item>the mic of the same physical device the game plays on (headset → its mic). Keeps Bluetooth headphones
        /// in call mode, where features like speak-to-chat don't silence the game while you talk;</item>
        /// <item>Windows' default communications mic (what Discord/Teams use);</item>
        /// <item>Windows' default mic; 4. the first device.</item>
        /// </list>
        /// </summary>
        private static string ResolveAutoDevice(AudioRouting routing, out string reason)
        {
            if (routing.HasOutput && routing.Output.IsExternal)
            {
                foreach (var input in routing.Inputs)
                {
                    if (!input.IsSamePhysicalDevice(routing.Output)) continue;
                    string match = FindUnityDevice(input.Name);
                    if (match != null)
                    {
                        reason = $"auto: mic of the output device ({routing.Output.Name})";
                        return match;
                    }
                }
            }

            string communications = FindUnityDevice(AudioOutput.GetDefaultInputDeviceName(true));
            if (communications != null)
            {
                reason = "auto: Windows default communications mic";
                return communications;
            }

            string general = FindUnityDevice(AudioOutput.GetDefaultInputDeviceName(false));
            if (general != null)
            {
                reason = "auto: Windows default mic";
                return general;
            }

            reason = "auto: first available mic";
            return Microphone.devices[0];
        }

        /// <summary> Unity's name for an endpoint name — Unity may shorten long names, so match either way. </summary>
        private static string FindUnityDevice(string endpointName)
        {
            if (string.IsNullOrEmpty(endpointName)) return null;

            foreach (var device in Microphone.devices)
            {
                if (device == endpointName || endpointName.StartsWith(device, StringComparison.Ordinal) ||
                    device.StartsWith(endpointName, StringComparison.Ordinal))
                    return device;
            }

            return null;
        }

        private void UpdateSpeakToChatRisk(AudioRouting routing)
        {
            bool risk = false;
            if (routing.HasOutput && routing.Output.IsBluetooth)
            {
                risk = true;
                foreach (var input in routing.Inputs)
                {
                    if (input.IsSamePhysicalDevice(routing.Output) && FindUnityDevice(input.Name) == _recordingDevice)
                        risk = false;
                }
            }

            if (risk != SpeakToChatRisk)
            {
                SpeakToChatRisk = risk;
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// Every few seconds while recording: follow output changes (headset plugged in / switched) in Auto mode and
        /// keep <see cref="SpeakToChatRisk"/> current. A handful of COM calls on Windows; nothing elsewhere.
        /// </summary>
        private void CheckRouting()
        {
            if (Time.unscaledTime < _nextRoutingCheck) return;
            _nextRoutingCheck = Time.unscaledTime + ROUTING_CHECK_SECONDS;

            var routing = AudioRouting.Read();
            if (Device == AUTO_DEVICE)
            {
                string preferred = ResolveAutoDevice(routing, out string reason);
                if (preferred != _recordingDevice)
                {
                    this.Log($"[Microphone] Audio devices changed — switching to '{preferred}' ({reason}).");
                    Restart();
                    return;
                }
            }

            UpdateSpeakToChatRisk(routing);
        }

        /// <summary> Snapshot of output + inputs for one decision. </summary>
        private readonly struct AudioRouting
        {
            public readonly bool HasOutput;
            public readonly AudioDeviceInfo Output;
            public readonly List<AudioDeviceInfo> Inputs;

            private AudioRouting(bool hasOutput, AudioDeviceInfo output, List<AudioDeviceInfo> inputs)
            {
                HasOutput = hasOutput;
                Output = output;
                Inputs = inputs;
            }

            public static AudioRouting Read()
            {
                bool hasOutput = AudioOutput.TryGetOutputDevice(out var output);
                return new AudioRouting(hasOutput, output, AudioOutput.GetInputDevices());
            }
        }

        private void StopRecording()
        {
            Microphone.End(_recordingDevice);
            UnityEngine.Object.Destroy(_clip);
            _clip = null;
            Changed?.Invoke();
        }

        /// <summary>
        /// Recovers from a device that stopped recording (unplugged headset) or that is "recording" without delivering
        /// samples — seen with DSP-processed laptop mics (Intel Smart Sound + Dolby) on the first open; reopening fixes it.
        /// </summary>
        private bool EnsureRecordingHealthy()
        {
            if (!IsRecording) return false;

            if (!Microphone.IsRecording(_recordingDevice))
            {
                this.Log($"[Microphone] '{_recordingDevice}' stopped recording — restarting.", LogLevel.Warning);
                Restart();
                return IsRecording;
            }

            int position = Microphone.GetPosition(_recordingDevice);
            if (position != _lastPosition)
            {
                _lastPosition = position;
                _lastDataTime = Time.unscaledTime;
            }
            else if (Time.unscaledTime - _lastDataTime > STALL_SECONDS)
            {
                this.Log($"[Microphone] '{_recordingDevice}' delivered no audio for {STALL_SECONDS} s — reopening it.", LogLevel.Warning);
                Restart();
                return IsRecording;
            }

            CheckRouting();
            return IsRecording;
        }

        private void Restart()
        {
            StopRecording();
            StartRecording();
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
