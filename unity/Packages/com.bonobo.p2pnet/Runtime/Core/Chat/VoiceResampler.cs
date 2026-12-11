using System;

namespace P2PNet
{
    /// <summary>
    /// 스트리밍 선형 리샘플러(모노). 마이크 샘플레이트를 코덱 샘플레이트로 바꿀 때 씁니다.
    /// 조각 경계를 넘어 상태를 이어 가므로 잘게 나눠 넣어도 결과가 같습니다.
    /// </summary>
    public sealed class VoiceResampler
    {
        private readonly double _step;

        // 입력 타임라인 위치. 0은 직전 조각의 마지막 샘플(_last), k(1 이상)는 이번 조각의 k-1번째 샘플입니다.
        private double _pos = 1.0;
        private float _last;

        public int InputRate { get; }
        public int OutputRate { get; }

        public VoiceResampler(int inputRate, int outputRate)
        {
            if (inputRate < 1000 || inputRate > 192000) throw new ArgumentOutOfRangeException(nameof(inputRate));
            if (outputRate < 1000 || outputRate > 192000) throw new ArgumentOutOfRangeException(nameof(outputRate));
            InputRate = inputRate;
            OutputRate = outputRate;
            _step = (double)inputRate / outputRate;
        }

        /// <summary>이 입력 길이에서 나올 수 있는 최대 출력 샘플 수.</summary>
        public int MaxOutput(int inputLength) => (int)Math.Ceiling((inputLength + 1) / _step) + 1;

        /// <summary><paramref name="input"/>을 바꿔 <paramref name="output"/>에 쓰고, 쓴 샘플 수를 돌려줍니다.</summary>
        public int Process(ReadOnlySpan<float> input, Span<float> output)
        {
            int n = input.Length;
            if (n == 0) return 0;
            if (InputRate == OutputRate)
            {
                if (output.Length < n) throw new ArgumentException("output too small");
                input.CopyTo(output);
                return n;
            }
            int written = 0;
            while (true)
            {
                int i = (int)_pos;
                if (i + 1 > n) break;
                float a = i == 0 ? _last : input[i - 1];
                float b = input[i];
                if (written >= output.Length) throw new ArgumentException("output too small");
                output[written++] = a + (b - a) * (float)(_pos - i);
                _pos += _step;
            }
            _pos -= n;
            _last = input[n - 1];
            return written;
        }

        public void Reset()
        {
            _pos = 1.0;
            _last = 0;
        }
    }
}
