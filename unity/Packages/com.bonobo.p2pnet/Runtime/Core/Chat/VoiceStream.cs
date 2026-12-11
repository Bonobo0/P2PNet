using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 말하는 사람 한 명의 재생 스트림. 디코딩한 프레임을 순서대로 모아 두는 지터 버퍼와 출력 샘플레이트로 바꾸는 선형 리샘플러입니다.
    /// <see cref="Push"/>는 네트워크 스레드(메인 스레드)에서, <see cref="Read"/>는 오디오 스레드에서 불러도 됩니다(내부 잠금).
    /// </summary>
    /// <remarks>
    /// 재생은 <see cref="TargetFrames"/>개가 모이면 시작합니다. 버퍼가 비면(언더런) 다시 모일 때까지 조용히 기다립니다.
    /// 이미 재생한 순번보다 늦게 온 프레임은 버리고, 버퍼가 <see cref="MaxFrames"/>를 넘으면 가장 오래된 것부터 버려 지연을 줄입니다.
    /// </remarks>
    public sealed class VoiceStream
    {
        private readonly object _lock = new object();
        private readonly SortedDictionary<long, short[]> _frames = new SortedDictionary<long, short[]>();
        private readonly Stack<short[]> _pool = new Stack<short[]>();
        private readonly int _frameSamples;

        private bool _hasLast;
        private long _lastPushed;
        private bool _playing;
        private bool _hasPlayed;
        private bool _primed;
        private long _nextSeq;
        private short[] _current;
        private int _currentOffset;

        // 리샘플러 상태
        private float _s0;
        private float _s1;
        private double _phase;

        public PlayerRef Speaker { get; }
        public int SampleRate { get; }
        public int FrameSamples => _frameSamples;

        /// <summary>재생을 시작하기 전에 모을 프레임 수(지터 버퍼 깊이).</summary>
        public int TargetFrames { get; }

        /// <summary>버퍼에 둘 최대 프레임 수.</summary>
        public int MaxFrames { get; }

        /// <summary>재생 중이면 true(버퍼링 중이거나 언더런이면 false).</summary>
        public bool IsPlaying
        {
            get { lock (_lock) return _playing; }
        }

        /// <summary>버퍼에 있는 프레임 수.</summary>
        public int BufferedFrames
        {
            get { lock (_lock) return _frames.Count; }
        }

        /// <summary>늦게 와서 버린 프레임 수.</summary>
        public long LateFrames { get; private set; }

        /// <summary>버퍼가 넘쳐 버린 프레임 수.</summary>
        public long OverflowFrames { get; private set; }

        /// <summary>버퍼가 비어 재생이 멈춘 횟수.</summary>
        public long Underruns { get; private set; }

        public VoiceStream(PlayerRef speaker, int sampleRate, int frameSamples, int targetFrames = 3, int maxFrames = 25)
        {
            if (sampleRate < 1000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
            if (frameSamples < 1) throw new ArgumentOutOfRangeException(nameof(frameSamples));
            if (targetFrames < 1) throw new ArgumentOutOfRangeException(nameof(targetFrames));
            if (maxFrames < targetFrames) throw new ArgumentOutOfRangeException(nameof(maxFrames));
            Speaker = speaker;
            SampleRate = sampleRate;
            _frameSamples = frameSamples;
            TargetFrames = targetFrames;
            MaxFrames = maxFrames;
        }

        /// <summary>16비트 순번(0~65535, 넘치면 0으로 돌아감)을 앞 순번 기준으로 펼친 값.</summary>
        public static long Unwrap(long last, ushort sequence)
        {
            long candidate = (last & ~0xFFFFL) | sequence;
            if (candidate < last - 0x8000) candidate += 0x10000;
            else if (candidate > last + 0x8000) candidate -= 0x10000;
            return candidate;
        }

        /// <summary>디코딩한 프레임을 넣습니다. 늦거나 겹친 프레임은 버리고 false를 돌려줍니다.</summary>
        public bool Push(ushort sequence, ReadOnlySpan<short> pcm)
        {
            lock (_lock)
            {
                long seq = _hasLast ? Unwrap(_lastPushed, sequence) : sequence;
                if (_hasPlayed && seq < _nextSeq)
                {
                    if (_playing || _nextSeq - seq <= MaxFrames)
                    {
                        LateFrames++;
                        return false;
                    }
                    // 쉬는 동안 순번이 크게 뒤로 갔으면 보내는 쪽이 새로 시작한 것으로 봅니다.
                    _hasPlayed = false;
                    _hasLast = false;
                    seq = sequence;
                }
                if (_frames.ContainsKey(seq)) return false;
                if (!_hasLast || seq > _lastPushed) _lastPushed = seq;
                _hasLast = true;

                var frame = _pool.Count > 0 ? _pool.Pop() : new short[_frameSamples];
                int n = Math.Min(pcm.Length, _frameSamples);
                pcm.Slice(0, n).CopyTo(frame);
                if (n < _frameSamples) Array.Clear(frame, n, _frameSamples - n);
                _frames.Add(seq, frame);

                while (_frames.Count > MaxFrames)
                {
                    long oldest = First();
                    _pool.Push(_frames[oldest]);
                    _frames.Remove(oldest);
                    OverflowFrames++;
                    if (_playing && oldest >= _nextSeq) _nextSeq = oldest + 1;
                }
                if (!_playing && _frames.Count >= TargetFrames)
                {
                    _playing = true;
                    _hasPlayed = true;
                    _primed = false;
                    _nextSeq = First();
                    _current = null;
                    _currentOffset = 0;
                }
                return true;
            }
        }

        /// <summary>
        /// 출력 샘플레이트 <paramref name="outputRate"/>로 모노 샘플을 채웁니다(-1~1). 재생할 것이 없으면 0으로 채웁니다.
        /// 실제 음성 샘플을 하나라도 썼으면 true.
        /// </summary>
        public bool Read(Span<float> output, int outputRate)
        {
            if (outputRate < 1000) throw new ArgumentOutOfRangeException(nameof(outputRate));
            lock (_lock)
            {
                if (!_playing && _current == null)
                {
                    output.Clear();
                    _s0 = _s1 = 0;
                    _phase = 0;
                    return false;
                }
                double step = (double)SampleRate / outputRate;
                bool any = false;
                if (!_primed)
                {
                    // 재생을 시작할 때 보간용 두 샘플을 먼저 채워 지연을 없앱니다.
                    _primed = true;
                    _phase = 0;
                    any |= NextSample(out short first);
                    _s0 = first / 32768f;
                    any |= NextSample(out short second);
                    _s1 = second / 32768f;
                }
                for (int i = 0; i < output.Length; i++)
                {
                    output[i] = _s0 + (_s1 - _s0) * (float)_phase;
                    _phase += step;
                    while (_phase >= 1.0)
                    {
                        _phase -= 1.0;
                        _s0 = _s1;
                        if (NextSample(out short sample))
                        {
                            any = true;
                            _s1 = sample / 32768f;
                        }
                        else
                        {
                            _s1 = 0;
                        }
                    }
                }
                return any;
            }
        }

        /// <summary>버퍼를 비우고 처음 상태로 돌립니다.</summary>
        public void Reset()
        {
            lock (_lock)
            {
                foreach (var frame in _frames.Values) _pool.Push(frame);
                _frames.Clear();
                _hasLast = false;
                _hasPlayed = false;
                _playing = false;
                _primed = false;
                _current = null;
                _currentOffset = 0;
                _s0 = _s1 = 0;
                _phase = 0;
            }
        }

        private bool NextSample(out short sample)
        {
            while (true)
            {
                if (_current != null)
                {
                    if (_currentOffset < _current.Length)
                    {
                        sample = _current[_currentOffset++];
                        return true;
                    }
                    _pool.Push(_current);
                    _current = null;
                }
                if (!_playing)
                {
                    sample = 0;
                    return false;
                }
                if (_frames.Count == 0)
                {
                    // 언더런: 다시 TargetFrames개가 모일 때까지 기다립니다.
                    _playing = false;
                    _primed = false;
                    Underruns++;
                    sample = 0;
                    return false;
                }
                long first = First();
                if (first > _nextSeq)
                {
                    // 빠진 프레임 하나만큼 조용히 넘어갑니다(손실 은닉은 받을 때 디코더가 이미 했습니다).
                    _nextSeq++;
                    _current = _pool.Count > 0 ? _pool.Pop() : new short[_frameSamples];
                    Array.Clear(_current, 0, _current.Length);
                    _currentOffset = 0;
                    continue;
                }
                _current = _frames[first];
                _frames.Remove(first);
                _currentOffset = 0;
                _nextSeq = first + 1;
            }
        }

        private long First()
        {
            using (var e = _frames.Keys.GetEnumerator())
            {
                e.MoveNext();
                return e.Current;
            }
        }
    }
}
