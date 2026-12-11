using System;

namespace P2PNet
{
    /// <summary>
    /// 음성 코덱. 모노 16비트 PCM 프레임을 압축합니다. 보낸 쪽과 받는 쪽이 같은 <see cref="Id"/>의 코덱을 등록해야 합니다.
    /// 기본 제공은 <see cref="ImaAdpcmCodec"/>(Id 1)입니다. Opus 같은 다른 코덱은 128 이상의 Id로 직접 구현해서
    /// <see cref="VoiceChat.RegisterCodec"/>로 등록하세요.
    /// </summary>
    public interface IVoiceCodec
    {
        /// <summary>패킷에 실리는 코덱 번호. 1~127은 P2PNet 예약, 128~255는 앱 정의.</summary>
        byte Id { get; }

        /// <summary>샘플레이트(Hz).</summary>
        int SampleRate { get; }

        /// <summary>프레임 하나의 샘플 수(예: 16 kHz 20 ms = 320).</summary>
        int FrameSamples { get; }

        /// <summary>프레임 하나를 인코딩했을 때의 최대 바이트 수. <see cref="VoiceChat.MaxPayloadBytes"/> 이하여야 합니다.</summary>
        int MaxEncodedBytes { get; }

        /// <summary>보내는 쪽 인코더를 만듭니다. 플레이어마다 하나씩 씁니다.</summary>
        IVoiceEncoder CreateEncoder();

        /// <summary>받는 쪽 디코더를 만듭니다. 말하는 사람마다 하나씩 씁니다.</summary>
        IVoiceDecoder CreateDecoder();
    }

    public interface IVoiceEncoder
    {
        /// <summary><paramref name="pcm"/>(FrameSamples개)을 인코딩해 <paramref name="output"/>에 쓰고 바이트 수를 돌려줍니다.</summary>
        int Encode(ReadOnlySpan<short> pcm, Span<byte> output);
    }

    public interface IVoiceDecoder
    {
        /// <summary>프레임 하나를 디코딩해 <paramref name="pcm"/>에 쓰고 샘플 수를 돌려줍니다. 형식이 틀리면 -1.</summary>
        int Decode(ReadOnlySpan<byte> data, Span<short> pcm);

        /// <summary>잃어버린 프레임 하나를 메웁니다(패킷 손실 은닉). 샘플 수를 돌려줍니다.</summary>
        int DecodeMissing(Span<short> pcm);
    }

    /// <summary>
    /// IMA ADPCM 코덱(4비트/샘플, 압축률 4:1). 프레임마다 디코더 상태(예측값, 스텝 인덱스)를 헤더에 실어
    /// 손실이 생겨도 다음 프레임부터 바로 복구됩니다. 16 kHz 20 ms 프레임은 164바이트(약 66 kbps)입니다.
    /// </summary>
    /// <remarks>프레임 형식: i16 predictor(LE) + u8 stepIndex + u8 0 + 샘플당 4비트(앞 샘플이 하위 니블).</remarks>
    public sealed class ImaAdpcmCodec : IVoiceCodec
    {
        public const byte CodecId = 1;
        public const int HeaderBytes = 4;

        private static readonly int[] StepTable =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
            50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
            337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
            2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
            15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
        };

        private static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };

        public byte Id => CodecId;
        public int SampleRate { get; }
        public int FrameSamples { get; }
        public int MaxEncodedBytes => HeaderBytes + (FrameSamples + 1) / 2;

        /// <param name="sampleRate">8000, 12000, 16000, 24000, 48000 중 하나.</param>
        /// <param name="frameMilliseconds">10, 20, 40, 60 중 하나.</param>
        public ImaAdpcmCodec(int sampleRate = 16000, int frameMilliseconds = 20)
        {
            if (sampleRate != 8000 && sampleRate != 12000 && sampleRate != 16000 && sampleRate != 24000 && sampleRate != 48000)
                throw new ArgumentException("sampleRate must be 8000, 12000, 16000, 24000 or 48000");
            if (frameMilliseconds != 10 && frameMilliseconds != 20 && frameMilliseconds != 40 && frameMilliseconds != 60)
                throw new ArgumentException("frameMilliseconds must be 10, 20, 40 or 60");
            SampleRate = sampleRate;
            FrameSamples = sampleRate * frameMilliseconds / 1000;
            if (MaxEncodedBytes > VoiceChat.MaxPayloadBytes)
                throw new ArgumentException($"frame too large for one packet ({MaxEncodedBytes} > {VoiceChat.MaxPayloadBytes} bytes)");
        }

        public IVoiceEncoder CreateEncoder() => new Encoder(FrameSamples);
        public IVoiceDecoder CreateDecoder() => new Decoder(FrameSamples);

        private sealed class Encoder : IVoiceEncoder
        {
            private readonly int _frameSamples;
            private int _predictor;
            private int _index;

            public Encoder(int frameSamples) => _frameSamples = frameSamples;

            public int Encode(ReadOnlySpan<short> pcm, Span<byte> output)
            {
                if (pcm.Length != _frameSamples) throw new ArgumentException($"expected {_frameSamples} samples, got {pcm.Length}");
                int size = HeaderBytes + (pcm.Length + 1) / 2;
                if (output.Length < size) throw new ArgumentException("output too small");
                output[0] = (byte)_predictor;
                output[1] = (byte)(_predictor >> 8);
                output[2] = (byte)_index;
                output[3] = 0;
                for (int i = 0; i < pcm.Length; i++)
                {
                    int nibble = EncodeSample(pcm[i], ref _predictor, ref _index);
                    int at = HeaderBytes + (i >> 1);
                    if ((i & 1) == 0) output[at] = (byte)nibble;
                    else output[at] |= (byte)(nibble << 4);
                }
                return size;
            }
        }

        private sealed class Decoder : IVoiceDecoder
        {
            private readonly int _frameSamples;
            private short _last;

            public Decoder(int frameSamples) => _frameSamples = frameSamples;

            public int Decode(ReadOnlySpan<byte> data, Span<short> pcm)
            {
                int count = (data.Length - HeaderBytes) * 2;
                if (data.Length < HeaderBytes || count < _frameSamples || count > _frameSamples + 1 || data[2] > 88 || pcm.Length < _frameSamples)
                    return -1;
                int predictor = (short)(data[0] | (data[1] << 8));
                int index = data[2];
                for (int i = 0; i < _frameSamples; i++)
                {
                    int b = data[HeaderBytes + (i >> 1)];
                    int nibble = (i & 1) == 0 ? b & 0x0F : b >> 4;
                    pcm[i] = DecodeSample(nibble, ref predictor, ref index);
                }
                _last = pcm[_frameSamples - 1];
                return _frameSamples;
            }

            public int DecodeMissing(Span<short> pcm)
            {
                // 마지막 샘플에서 0으로 서서히 줄여 딸깍 소리를 막습니다.
                int n = Math.Min(pcm.Length, _frameSamples);
                for (int i = 0; i < n; i++) pcm[i] = (short)(_last * (n - 1 - i) / Math.Max(1, n));
                _last = 0;
                return n;
            }
        }

        private static int EncodeSample(short sample, ref int predictor, ref int index)
        {
            int step = StepTable[index];
            int diff = sample - predictor;
            int nibble = 0;
            if (diff < 0)
            {
                nibble = 8;
                diff = -diff;
            }
            int delta = step >> 3;
            if (diff >= step)
            {
                nibble |= 4;
                diff -= step;
                delta += step;
            }
            step >>= 1;
            if (diff >= step)
            {
                nibble |= 2;
                diff -= step;
                delta += step;
            }
            step >>= 1;
            if (diff >= step)
            {
                nibble |= 1;
                delta += step;
            }
            predictor += (nibble & 8) != 0 ? -delta : delta;
            predictor = Clamp16(predictor);
            index = Math.Max(0, Math.Min(88, index + IndexTable[nibble]));
            return nibble;
        }

        private static short DecodeSample(int nibble, ref int predictor, ref int index)
        {
            int step = StepTable[index];
            int delta = step >> 3;
            if ((nibble & 4) != 0) delta += step;
            if ((nibble & 2) != 0) delta += step >> 1;
            if ((nibble & 1) != 0) delta += step >> 2;
            predictor += (nibble & 8) != 0 ? -delta : delta;
            predictor = Clamp16(predictor);
            index = Math.Max(0, Math.Min(88, index + IndexTable[nibble]));
            return (short)predictor;
        }

        private static int Clamp16(int value) => value > short.MaxValue ? short.MaxValue : value < short.MinValue ? short.MinValue : value;
    }
}
