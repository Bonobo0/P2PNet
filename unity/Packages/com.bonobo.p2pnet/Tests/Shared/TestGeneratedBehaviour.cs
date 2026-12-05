using System.Collections.Generic;
using UnityEngine;

namespace P2PNet.Tests
{
    public enum TestTeam : byte
    {
        Red,
        Blue,
    }

    /// <summary>
    /// Source Generator가 Unity에서 동작하는지 확인하는 테스트 behaviour.
    /// 상태 레이아웃(PlayMode Core 봇이 같은 순서로 읽고 씀): varint score, quantized position(±100, 0.01),
    /// string title(32), u8 team, 4×u8 tint, PlayerRef owner.
    /// </summary>
    public partial class TestGeneratedBehaviour : NetworkBehaviour
    {
        public const float Range = 100f;
        public const float Precision = 0.01f;

        [Networked] private int _score;
        [Networked(Min = -Range, Max = Range, Precision = Precision)] private Vector3 _position;
        [Networked(MaxLength = 32)] private string _title;
        [Networked] private TestTeam _team;
        [Networked] private Color32 _tint;
        [field: Networked] public PlayerRef Owner { get; set; }

        public readonly List<string> Shouts = new List<string>();
        public RpcInfo LastInfo;
        public int ScoreRequests;

        /// <summary>누구나 호출, 모두 실행.</summary>
        [Rpc]
        private void Shout(string message, int volume, RpcInfo info)
        {
            Shouts.Add($"{message}:{volume}:{info.Source.RawValue}");
            LastInfo = info;
        }

        /// <summary>Input Authority만 호출, State Authority(호스트)만 실행.</summary>
        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RequestScore(int delta, RpcInfo info)
        {
            ScoreRequests++;
            Score += delta;
        }
    }
}
