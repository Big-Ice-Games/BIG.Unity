using UnityEngine;

namespace BIG.Unity
{
    /// <summary>
    /// "Hear yourself" microphone test for audio settings: plays the microphone back (2D, with a delay) so the player
    /// checks the mic AND the output in one go, before joining a game. Records through <see cref="MicrophoneInput"/>,
    /// so it uses exactly the device and gain the game will use. Respects mode Off (nothing is recorded then).
    /// Route its AudioSource to your voice mixer group if you have one.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class MicrophoneLoopbackTest : BaseBehaviour
    {
        [Inject] private MicrophoneInput _microphone;

        [SerializeField, Range(0f, 3f), Tooltip("Delay before you hear yourself — long enough not to talk over it.")]
        private float _delaySeconds = 1f;

        private readonly object _lock = new object();
        private float[] _ring = new float[0];
        private int _read;
        private int _write;
        private int _count;

        private AudioSource _source;
        private AudioClip _clip;
        private MicrophoneReader _reader;
        private float[] _frame = new float[0];
        private int _epoch = -1;

        public bool IsRunning => _reader != null;

        protected override void Awake()
        {
            base.Awake();
            _source = GetComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.spatialBlend = 0f;
        }

        public void Begin()
        {
            if (IsRunning) return;
            _reader = _microphone.OpenReader();
            _epoch = -1;
        }

        public void End()
        {
            if (!IsRunning) return;
            _reader.Dispose();
            _reader = null;
            _source.Stop();
            Destroy(_clip);
            _clip = null;
        }

        public void Toggle()
        {
            if (IsRunning) End();
            else Begin();
        }

        private void Update()
        {
            if (!IsRunning) return;

            int sampleRate = _microphone.SampleRate;
            if (sampleRate == 0) return; // Mode Off or no device.

            if (_microphone.Epoch != _epoch)
            {
                // (Re)started recording — rebuild the stream at the device's rate and re-prime the delay.
                _epoch = _microphone.Epoch;
                _frame = new float[sampleRate / 50];
                lock (_lock)
                {
                    _ring = new float[sampleRate * 4];
                    _read = _write = _count = 0;
                    AppendSilence((int)(_delaySeconds * sampleRate));
                }

                _source.Stop();
                Destroy(_clip);
                _clip = AudioClip.Create("MicrophoneLoopback", sampleRate, 1, sampleRate, true, OnPcmRead);
                _source.clip = _clip;
                _source.Play();
            }

            while (_reader.TryRead(_frame))
            {
                lock (_lock)
                {
                    for (int i = 0; i < _frame.Length; i++)
                    {
                        if (_count == _ring.Length)
                        {
                            _read = (_read + 1) % _ring.Length;
                            _count--;
                        }
                        _ring[_write] = _frame[i];
                        _write = (_write + 1) % _ring.Length;
                        _count++;
                    }
                }
            }
        }

        private void AppendSilence(int samples)
        {
            samples = Mathf.Min(samples, _ring.Length);
            for (int i = 0; i < samples; i++)
            {
                _ring[_write] = 0f;
                _write = (_write + 1) % _ring.Length;
            }
            _count += samples;
        }

        /// <summary> Audio thread. </summary>
        private void OnPcmRead(float[] data)
        {
            lock (_lock)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    if (_count > 0)
                    {
                        data[i] = _ring[_read];
                        _read = (_read + 1) % _ring.Length;
                        _count--;
                    }
                    else
                    {
                        data[i] = 0f;
                    }
                }
            }
        }

        protected override void OnDisable()
        {
            End();
            base.OnDisable();
        }
    }
}
