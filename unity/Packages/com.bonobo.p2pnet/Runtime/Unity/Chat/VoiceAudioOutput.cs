using System;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// 말하는 사람 한 명의 출력. 1로 채운 클립을 틀고 있는 AudioSource에서 <see cref="VoiceStream"/>의 소리를 곱해 냅니다.
    /// <see cref="NetworkVoiceChat"/>가 만들고 없앱니다.
    /// </summary>
    [AddComponentMenu("")]
    public sealed class VoiceAudioOutput : MonoBehaviour
    {
        [NonSerialized] private VoiceStream _stream;
        [NonSerialized] private AudioSource _source;
        [NonSerialized] private int _outputRate = 48000;
        [NonSerialized] private float[] _mono = new float[4096];

        public VoiceStream Stream => _stream;
        public AudioSource Source => _source;

        internal void Attach(VoiceStream stream, AudioSource source)
        {
            _outputRate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            _source = source;
            _stream = stream;
        }

        internal void Detach() => _stream = null;

        private void OnEnable()
        {
            if (AudioSettings.outputSampleRate > 0) _outputRate = AudioSettings.outputSampleRate;
        }

        // 오디오 스레드에서 불립니다.
        private void OnAudioFilterRead(float[] data, int channels)
        {
            var stream = _stream;
            int frames = data.Length / Math.Max(1, channels);
            if (stream == null)
            {
                Array.Clear(data, 0, data.Length);
                return;
            }
            if (_mono.Length < frames) _mono = new float[frames];
            var mono = new Span<float>(_mono, 0, frames);
            stream.Read(mono, _outputRate);
            for (int i = 0; i < frames; i++)
            {
                float v = mono[i];
                int at = i * channels;
                for (int c = 0; c < channels; c++) data[at + c] *= v;
            }
        }
    }
}
