using System;
using System.Collections.Generic;
using UnityEngine;

namespace P2PNet
{
    /// <summary>언제 마이크 소리를 보낼지.</summary>
    public enum VoiceTransmitMode
    {
        /// <summary>항상 보냅니다.</summary>
        Always,
        /// <summary><see cref="NetworkVoiceChat.PushToTalk"/>가 true인 동안만 보냅니다. 키 입력은 게임이 연결하세요.</summary>
        PushToTalk,
        /// <summary>소리 크기가 <see cref="NetworkVoiceChat.VoiceActivityThreshold"/>를 넘으면 보냅니다.</summary>
        VoiceActivity,
    }

    /// <summary>
    /// 룸 음성 채팅 컴포넌트. <see cref="NetworkManager"/>의 연결이 생기면 Core <see cref="VoiceChat"/>를 붙여서
    /// 마이크를 20 ms 프레임으로 잘라 보내고, 말하는 사람마다 자식 오브젝트에 AudioSource를 만들어 재생합니다.
    /// 기본은 3D 음성입니다(<see cref="Spatial"/>). 말하는 사람의 AudioSource를 매 프레임 그 플레이어의 아바타 위치로 옮기므로
    /// <c>AudioSource.PlayClipAtPoint</c>처럼 AudioListener와의 거리에 따라 작아집니다.
    /// 아바타는 그 플레이어가 Input Authority를 가진 NetworkObject이고, <see cref="SetSpeakerAnchor"/>나
    /// <see cref="SpeakerAnchorResolver"/>로 바꿀 수 있습니다. 아바타가 없으면(로비 등) <see cref="HearSpeakersWithoutAvatar"/>에 따라 2D로 듣습니다.
    /// </summary>
    /// <remarks>
    /// 모바일은 마이크 권한을 게임이 먼저 받아야 합니다. WebGL은 Unity Microphone을 지원하지 않아 듣기만 합니다.
    /// 기본 코덱은 IMA ADPCM(16 kHz, 약 66 kbps/명)입니다. Opus 등은 <see cref="IVoiceCodec"/>를 구현해 <see cref="CodecOverride"/>에 넣으세요.
    /// </remarks>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-999)]
    [AddComponentMenu("P2PNet/Network Voice Chat")]
    public sealed class NetworkVoiceChat : MonoBehaviour
    {
        /// <summary>아바타를 찾지 못한 말하는 사람을 다시 찾는 간격(초).</summary>
        internal const float AnchorRetrySeconds = 0.5f;

        [Tooltip("NetworkManager to follow. Empty uses a NetworkManager on this object or its parents, then NetworkManager.Instance.")]
        public NetworkManager Manager;

        [Header("Capture")]
        [Tooltip("Capture and send the microphone. Turn off for listen-only players.")]
        public bool CaptureEnabled = true;

        [Tooltip("Microphone device name. Empty uses the system default device.")]
        public string MicrophoneDevice = "";

        [Tooltip("When to send microphone audio.")]
        public VoiceTransmitMode TransmitMode = VoiceTransmitMode.VoiceActivity;

        [Tooltip("RMS level (0-1) that counts as speaking in VoiceActivity mode.")]
        [Range(0f, 0.5f)]
        public float VoiceActivityThreshold = 0.02f;

        [Tooltip("Seconds to keep sending after the level drops below the threshold.")]
        [Range(0f, 2f)]
        public float VoiceActivityHoldSeconds = 0.3f;

        [Tooltip("Microphone gain applied before sending.")]
        [Range(0f, 4f)]
        public float InputGain = 1f;

        [Tooltip("Stop sending without releasing the microphone.")]
        public bool SelfMuted;

        [Header("Codec")]
        [Tooltip("Sample rate of the built-in IMA ADPCM codec: 8000, 12000, 16000, 24000 or 48000. Every player must use the same value.")]
        public int SampleRate = 16000;

        [Header("Playback")]
        [Tooltip("Optional AudioSource whose settings (mixer group, volume, spatial blend, rolloff, distances) each speaker copies.")]
        public AudioSource SpeakerTemplate;

        [Tooltip("Frames to buffer before playing (20 ms each). Higher values hide network jitter but add delay.")]
        [Range(1, 20)]
        public int JitterFrames = 3;

        [Tooltip("Frames the host accepts from one sender per second before dropping.")]
        [Range(10, 200)]
        public int MaxFramesPerSecond = 60;

        [Header("Spatial audio")]
        [Tooltip("Play each speaker at their avatar's position so the voice gets quieter with distance from the AudioListener, like AudioSource.PlayClipAtPoint. Off plays every voice as 2D.")]
        public bool Spatial = true;

        [Tooltip("How the voice gets quieter between Min Distance and Max Distance. Ignored when Speaker Template is set (its settings are used).")]
        public AudioRolloffMode Rolloff = AudioRolloffMode.Linear;

        [Tooltip("Within this distance the voice plays at full volume.")]
        [Min(0f)]
        public float MinDistance = 2f;

        [Tooltip("Distance at which the voice stops getting quieter (silent with Linear rolloff).")]
        [Min(0.01f)]
        public float MaxDistance = 30f;

        [Tooltip("Play speakers that have no avatar (lobby, spectators) as 2D. Off keeps them silent until they have one.")]
        public bool HearSpeakersWithoutAvatar = true;

        /// <summary>PushToTalk 모드에서 보낼지. 게임 입력(키, 버튼)에서 켜고 끄세요.</summary>
        [NonSerialized] public bool PushToTalk;

        /// <summary>내장 코덱 대신 쓸 코덱. 연결 전에 설정해야 하며 모든 플레이어가 같은 코덱을 써야 합니다.</summary>
        [NonSerialized] public IVoiceCodec CodecOverride;

        /// <summary>
        /// 말하는 사람의 소리를 낼 위치를 고릅니다. null을 돌려주면 기본 규칙(그 플레이어가 Input Authority를 가진 NetworkObject)을 씁니다.
        /// <see cref="SetSpeakerAnchor"/>로 정한 위치가 더 우선합니다.
        /// </summary>
        [NonSerialized] public Func<PlayerRef, Transform> SpeakerAnchorResolver;

        /// <summary>말하는 사람의 AudioSource가 생겼을 때.</summary>
        public event Action<PlayerRef, AudioSource> SpeakerAdded;

        /// <summary>말하는 사람의 AudioSource가 사라지기 직전.</summary>
        public event Action<PlayerRef> SpeakerRemoved;

        [NonSerialized] private VoiceChat _voice;
        [NonSerialized] private IRoomConnection _bound;
        [NonSerialized] private readonly Dictionary<PlayerRef, VoiceAudioOutput> _outputs = new Dictionary<PlayerRef, VoiceAudioOutput>();
        [NonSerialized] private readonly Dictionary<PlayerRef, Transform> _fixedAnchors = new Dictionary<PlayerRef, Transform>();
        [NonSerialized] private readonly Dictionary<PlayerRef, SpeakerPlacement> _placements = new Dictionary<PlayerRef, SpeakerPlacement>();
        [NonSerialized] private NetworkManager _boundManager;
        [NonSerialized] private readonly HashSet<PlayerRef> _muted = new HashSet<PlayerRef>();
        [NonSerialized] private readonly List<PlayerRef> _scratch = new List<PlayerRef>();
        [NonSerialized] private AudioClip _onesClip;

        // 캡처 상태
        [NonSerialized] private AudioClip _micClip;
        [NonSerialized] private string _micDevice;
        [NonSerialized] private int _micPosition;
        [NonSerialized] private float[] _micBuffer = new float[0];
        [NonSerialized] private float[] _resampled = new float[0];
        [NonSerialized] private VoiceResampler _resampler;
        [NonSerialized] private float[] _frame;
        [NonSerialized] private short[] _framePcm;
        [NonSerialized] private int _frameFill;
        [NonSerialized] private double _vadUntil;
        [NonSerialized] private bool _transmitting;
        [NonSerialized] private bool _warnedNoMic;

        /// <summary>지금 연결에 붙은 Core 음성 채팅. 룸 밖이면 null.</summary>
        public VoiceChat Voice => _voice;

        /// <summary>이번 프레임에 마이크 소리를 보냈으면 true.</summary>
        public bool IsTransmitting => _transmitting;

        /// <summary>마이크를 잡고 있으면 true.</summary>
        public bool IsCapturing => _micClip != null;

        /// <summary>마지막 프레임 입력의 RMS(0~1). 입력 레벨 표시용입니다.</summary>
        public float InputLevel { get; private set; }

        public bool IsSpeaking(PlayerRef player) => _voice != null && _voice.IsSpeaking(player);

        public AudioSource GetSpeakerSource(PlayerRef player) =>
            _outputs.TryGetValue(player, out var output) && output != null ? output.Source : null;

        /// <summary>이 플레이어의 목소리를 로컬에서 끕니다. 다음 룸에서도 유지됩니다.</summary>
        public void Mute(PlayerRef player)
        {
            if (!player.IsValid) return;
            _muted.Add(player);
            _voice?.Mute(player);
        }

        public void Unmute(PlayerRef player)
        {
            _muted.Remove(player);
            _voice?.Unmute(player);
        }

        public bool IsMuted(PlayerRef player) => _muted.Contains(player);

        /// <summary>
        /// 이 플레이어의 목소리를 <paramref name="anchor"/> 위치에서 냅니다(아바타 대신 머리 뼈 등). null이면 지정을 지웁니다.
        /// 룸이 바뀌어도 남으니, 플레이어가 나가면 지우세요.
        /// </summary>
        public void SetSpeakerAnchor(PlayerRef player, Transform anchor)
        {
            if (!player.IsValid) return;
            if (anchor == null) _fixedAnchors.Remove(player);
            else _fixedAnchors[player] = anchor;
            if (_placements.TryGetValue(player, out var placement)) placement.NextLookup = 0;
        }

        /// <summary>이 플레이어의 목소리가 지금 나는 위치. 2D로 듣고 있거나 말하는 사람이 아니면 null.</summary>
        public Transform GetSpeakerAnchor(PlayerRef player) =>
            _placements.TryGetValue(player, out var placement) ? placement.Anchor : null;

        private void Update()
        {
            Bind();
            if (_voice != null) Capture();
        }

        private void LateUpdate()
        {
            if (_outputs.Count == 0) return;
            float now = Time.unscaledTime;
            foreach (var pair in _outputs)
            {
                if (pair.Value == null) continue;
                if (!_placements.TryGetValue(pair.Key, out var placement)) continue;
                Place(pair.Key, pair.Value, placement, now);
            }
        }

        private void OnDisable() => Unbind();

        private void OnDestroy()
        {
            Unbind();
            if (_onesClip != null) Destroy(_onesClip);
            _onesClip = null;
        }

        internal VoiceChatSettings CreateSettings() => new VoiceChatSettings
        {
            JitterFrames = Mathf.Clamp(JitterFrames, 1, 20),
            MaxBufferedFrames = Mathf.Max(25, Mathf.Clamp(JitterFrames, 1, 20) * 4),
            MaxFramesPerSecond = Mathf.Clamp(MaxFramesPerSecond, 10, 200),
        };

        internal NetworkManager ResolveManager()
        {
            if (Manager != null) return Manager;
            var own = GetComponentInParent<NetworkManager>();
            return own != null ? own : NetworkManager.Instance;
        }

        private void Bind()
        {
            if (!isActiveAndEnabled) return;
            var manager = ResolveManager();
            var connection = manager != null ? manager.Connection : null;
            if (connection == _bound) return;
            Unbind();
            if (connection == null) return;
            IVoiceCodec codec;
            try
            {
                codec = CodecOverride ?? new ImaAdpcmCodec(SampleRate);
            }
            catch (ArgumentException ex)
            {
                Debug.LogError($"[P2PNet] NetworkVoiceChat: {ex.Message}", this);
                _bound = connection;
                return;
            }
            _bound = connection;
            _boundManager = manager;
            _voice = new VoiceChat(connection, CreateSettings(), codec);
            foreach (var p in _muted) _voice.Mute(p);
            _voice.SpeakerAdded += OnSpeakerAdded;
            _voice.SpeakerRemoved += OnSpeakerRemoved;
        }

        private void Unbind()
        {
            StopMicrophone();
            if (_voice != null)
            {
                _voice.SpeakerAdded -= OnSpeakerAdded;
                _voice.SpeakerRemoved -= OnSpeakerRemoved;
                _voice.Dispose();
            }
            _voice = null;
            _bound = null;
            _boundManager = null;
            _scratch.Clear();
            _scratch.AddRange(_outputs.Keys);
            foreach (var p in _scratch) OnSpeakerRemoved(p);
            _outputs.Clear();
            _placements.Clear();
            _transmitting = false;
        }

        // ---- 캡처 ----

        private void Capture()
        {
            _transmitting = false;
            if (!CaptureEnabled)
            {
                StopMicrophone();
                return;
            }
            if (_micClip == null && !StartMicrophone()) return;

            int position = Microphone.GetPosition(_micDevice);
            if (position < 0 || position >= _micClip.samples) return;
            int available = position - _micPosition;
            if (available < 0) available += _micClip.samples;
            if (available == 0) return;

            int channels = Mathf.Max(1, _micClip.channels);
            if (_micBuffer.Length < available * channels) _micBuffer = new float[available * channels];
            // 반복 클립의 GetData는 끝을 넘으면 처음으로 돌아가 읽습니다.
            if (!_micClip.GetData(_micBuffer, _micPosition)) return;
            _micPosition = position;
            if (channels > 1)
            {
                for (int i = 0; i < available; i++)
                {
                    float sum = 0;
                    for (int c = 0; c < channels; c++) sum += _micBuffer[i * channels + c];
                    _micBuffer[i] = sum / channels;
                }
            }

            int maxOut = _resampler.MaxOutput(available);
            if (_resampled.Length < maxOut) _resampled = new float[maxOut];
            int count = _resampler.Process(new ReadOnlySpan<float>(_micBuffer, 0, available), _resampled);
            for (int i = 0; i < count; i++)
            {
                _frame[_frameFill++] = _resampled[i];
                if (_frameFill == _frame.Length)
                {
                    _frameFill = 0;
                    SendFrame();
                }
            }
        }

        private void SendFrame()
        {
            double sum = 0;
            float gain = Mathf.Max(0f, InputGain);
            for (int i = 0; i < _frame.Length; i++)
            {
                float v = Mathf.Clamp(_frame[i] * gain, -1f, 1f);
                _framePcm[i] = (short)(v * 32767f);
                sum += v * v;
            }
            InputLevel = (float)Math.Sqrt(sum / _frame.Length);

            bool send;
            switch (TransmitMode)
            {
                case VoiceTransmitMode.Always:
                    send = true;
                    break;
                case VoiceTransmitMode.PushToTalk:
                    send = PushToTalk;
                    break;
                default:
                    double now = Time.realtimeSinceStartupAsDouble;
                    if (InputLevel >= VoiceActivityThreshold) _vadUntil = now + VoiceActivityHoldSeconds;
                    send = now <= _vadUntil;
                    break;
            }
            if (!send || SelfMuted) return;
            if (_voice.SendFrame(_framePcm)) _transmitting = true;
        }

        private bool StartMicrophone()
        {
            if (Application.platform == RuntimePlatform.WebGLPlayer || Microphone.devices.Length == 0)
            {
                if (!_warnedNoMic) Debug.LogWarning("[P2PNet] NetworkVoiceChat: no microphone available; listening only.", this);
                _warnedNoMic = true;
                return false;
            }
            string device = string.IsNullOrEmpty(MicrophoneDevice) ? null : MicrophoneDevice;
            int codecRate = _voice.Codec.SampleRate;
            Microphone.GetDeviceCaps(device, out int minRate, out int maxRate);
            int rate = codecRate;
            if (minRate != 0 || maxRate != 0) rate = Mathf.Clamp(codecRate, minRate, maxRate);
            var clip = Microphone.Start(device, true, 1, rate);
            if (clip == null)
            {
                if (!_warnedNoMic) Debug.LogWarning($"[P2PNet] NetworkVoiceChat: could not start microphone '{device ?? "default"}'.", this);
                _warnedNoMic = true;
                return false;
            }
            _micClip = clip;
            _micDevice = device;
            _micPosition = 0;
            _resampler = new VoiceResampler(clip.frequency, codecRate);
            _frame = new float[_voice.Codec.FrameSamples];
            _framePcm = new short[_voice.Codec.FrameSamples];
            _frameFill = 0;
            _warnedNoMic = false;
            return true;
        }

        private void StopMicrophone()
        {
            if (_micClip == null) return;
            Microphone.End(_micDevice);
            Destroy(_micClip);
            _micClip = null;
            _micDevice = null;
            _resampler = null;
            _frameFill = 0;
            InputLevel = 0;
        }

        // ---- 재생 ----

        private void OnSpeakerAdded(PlayerRef player, VoiceStream stream)
        {
            if (_outputs.ContainsKey(player)) OnSpeakerRemoved(player);
            var go = new GameObject($"Voice {player}");
            go.transform.SetParent(transform, false);
            var source = go.AddComponent<AudioSource>();
            CopySettings(SpeakerTemplate, source);
            source.clip = GetOnesClip();
            source.loop = true;
            source.playOnAwake = false;
            if (SpeakerTemplate == null) ApplySpatialSettings(source);
            var output = go.AddComponent<VoiceAudioOutput>();
            output.Attach(stream, source);
            var placement = new SpeakerPlacement { Blend = source.spatialBlend };
            _placements[player] = placement;
            Place(player, output, placement, Time.unscaledTime);
            source.Play();
            _outputs[player] = output;
            try
            {
                SpeakerAdded?.Invoke(player, source);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
        }

        private void OnSpeakerRemoved(PlayerRef player)
        {
            if (!_outputs.TryGetValue(player, out var output)) return;
            _outputs.Remove(player);
            _placements.Remove(player);
            try
            {
                SpeakerRemoved?.Invoke(player);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            if (output != null)
            {
                output.Detach();
                Destroy(output.gameObject);
            }
        }

        // ---- 3D 위치 ----

        private sealed class SpeakerPlacement
        {
            /// <summary>아바타가 있을 때 쓰는 spatialBlend(템플릿 값, 템플릿이 없으면 1).</summary>
            public float Blend = 1f;
            public Transform Anchor;
            /// <summary>기본 규칙으로 찾은 아바타. Input Authority가 바뀌거나 사라지면 다시 찾습니다.</summary>
            public NetworkObject Avatar;
            public float NextLookup;
        }

        // 템플릿이 없을 때 3D 설정을 넣습니다. Spatial은 매 프레임 Place에서 반영하므로 여기서는 보지 않습니다.
        private void ApplySpatialSettings(AudioSource source)
        {
            source.spatialBlend = 1f;
            source.rolloffMode = Rolloff;
            float min = Mathf.Max(0f, MinDistance);
            source.minDistance = min;
            source.maxDistance = Mathf.Max(min + 0.01f, MaxDistance);
            // 매 프레임 위치를 옮기므로(순간이동 포함) 도플러로 음이 흔들리지 않게 끕니다.
            source.dopplerLevel = 0f;
        }

        private void Place(PlayerRef player, VoiceAudioOutput output, SpeakerPlacement placement, float now)
        {
            var source = output.Source;
            if (source == null) return;
            bool spatial = Spatial && placement.Blend > 0f;
            Transform anchor = spatial ? FindAnchor(player, placement, now) : null;
            placement.Anchor = anchor;
            if (anchor != null)
            {
                output.transform.position = anchor.position;
                source.spatialBlend = placement.Blend;
                source.mute = false;
            }
            else
            {
                source.spatialBlend = 0f;
                source.mute = spatial && !HearSpeakersWithoutAvatar;
            }
        }

        private Transform FindAnchor(PlayerRef player, SpeakerPlacement placement, float now)
        {
            if (_fixedAnchors.TryGetValue(player, out var fixedAnchor))
            {
                if (fixedAnchor != null) return fixedAnchor;
                _fixedAnchors.Remove(player);
            }
            if (SpeakerAnchorResolver != null)
            {
                Transform custom = null;
                try
                {
                    custom = SpeakerAnchorResolver(player);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, this);
                }
                if (custom != null) return custom;
            }
            var avatar = placement.Avatar;
            if (avatar != null && avatar.IsSpawned && avatar.InputAuthority == player) return avatar.transform;
            placement.Avatar = null;
            if (now < placement.NextLookup) return null;
            placement.NextLookup = now + AnchorRetrySeconds;
            placement.Avatar = FindAvatar(_boundManager, player);
            return placement.Avatar != null ? placement.Avatar.transform : null;
        }

        /// <summary>그 플레이어가 Input Authority를 가진 첫 NetworkObject(생성 순서). 없으면 null.</summary>
        internal static NetworkObject FindAvatar(NetworkManager manager, PlayerRef player)
        {
            if (manager == null || !player.IsValid) return null;
            var objects = manager.SpawnedObjects;
            for (int i = 0; i < objects.Count; i++)
            {
                var obj = objects[i];
                if (obj != null && obj.IsSpawned && obj.InputAuthority == player) return obj;
            }
            return null;
        }

        private AudioClip GetOnesClip()
        {
            if (_onesClip != null) return _onesClip;
            // 1로 채운 클립을 틀고 OnAudioFilterRead에서 음성을 곱합니다. 그래야 AudioSource의 볼륨·3D 처리를 그대로 탑니다.
            int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            _onesClip = AudioClip.Create("P2PNet Voice", rate, 1, rate, false);
            var ones = new float[rate];
            for (int i = 0; i < ones.Length; i++) ones[i] = 1f;
            _onesClip.SetData(ones, 0);
            return _onesClip;
        }

        private static void CopySettings(AudioSource from, AudioSource to)
        {
            if (from == null)
            {
                to.spatialBlend = 0f;
                return;
            }
            to.outputAudioMixerGroup = from.outputAudioMixerGroup;
            to.volume = from.volume;
            to.pitch = 1f;
            to.priority = from.priority;
            to.panStereo = from.panStereo;
            to.spatialBlend = from.spatialBlend;
            to.reverbZoneMix = from.reverbZoneMix;
            to.dopplerLevel = from.dopplerLevel;
            to.spread = from.spread;
            to.rolloffMode = from.rolloffMode;
            to.minDistance = from.minDistance;
            to.maxDistance = from.maxDistance;
            to.bypassEffects = from.bypassEffects;
            to.bypassListenerEffects = from.bypassListenerEffects;
            to.bypassReverbZones = from.bypassReverbZones;
            if (from.rolloffMode == AudioRolloffMode.Custom)
                to.SetCustomCurve(AudioSourceCurveType.CustomRolloff, from.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
        }
    }
}
