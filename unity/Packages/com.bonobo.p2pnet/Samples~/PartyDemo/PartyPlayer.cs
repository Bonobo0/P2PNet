using UnityEngine;

namespace P2PNet.Samples.PartyDemo
{
    /// <summary>
    /// 파티 데모 플레이어. Input Authority의 입력으로 kinematic Rigidbody를 움직여 상자를 밉니다.
    /// 위치 동기화와 렌더 보간은 같은 오브젝트의 NetworkTransform이 맡습니다(자기 캐릭터는 예측, 남의 캐릭터는 보간).
    ///
    /// 색은 [Networked] 필드(Source Generator가 ColorIndex 프로퍼티와 직렬화 코드를 만듦, partial 필수),
    /// 이모트는 [Rpc]입니다.
    /// </summary>
    [RequireComponent(typeof(NetworkTransform), typeof(Rigidbody))]
    public sealed partial class PartyPlayer : NetworkBehaviour
    {
        public const float Speed = 6f;
        public const float ArenaHalfSize = 18f;
        private const float EmoteSeconds = 0.45f;

        private static readonly Color[] Palette =
        {
            new Color(0.95f, 0.33f, 0.31f), new Color(0.26f, 0.63f, 0.96f), new Color(0.40f, 0.80f, 0.36f),
            new Color(0.99f, 0.78f, 0.20f), new Color(0.67f, 0.43f, 0.93f), new Color(0.98f, 0.55f, 0.24f),
            new Color(0.30f, 0.85f, 0.82f), new Color(0.93f, 0.45f, 0.72f),
        };

        [Networked] private byte _colorIndex;

        private Rigidbody _body;
        private Vector3 _baseScale;
        private Renderer _renderer;
        private int _appliedColor = -1;
        private float _emoteStarted = -1f;

        public Color Color => Palette[ColorIndex % Palette.Length];

        /// <summary>마지막 Emote를 보낸 플레이어 (UI 표시용).</summary>
        public PlayerRef LastEmoteFrom { get; private set; }

        public override void Spawned()
        {
            _body = GetComponent<Rigidbody>();
            _renderer = GetComponentInChildren<Renderer>();
            _baseScale = transform.localScale;
            if (HasStateAuthority) ColorIndex = (byte)(Object.InputAuthority.RawValue % Palette.Length);
            ApplyColor();
        }

        public override void FixedUpdateNetwork()
        {
            if (!GetInput(out PartyInput input)) return;
            var move = input.Move;
            var next = transform.position + new Vector3(move.x, 0f, move.y) * (Speed * Runner.DeltaTime);
            next.x = Mathf.Clamp(next.x, -ArenaHalfSize, ArenaHalfSize);
            next.z = Mathf.Clamp(next.z, -ArenaHalfSize, ArenaHalfSize);
            // kinematic 이동: 이번 Tick의 Physics.Simulate에서 적용되고, 부딪힌 상자를 밉니다.
            _body.MovePosition(next);
        }

        public override void Render()
        {
            float t = _emoteStarted < 0 ? 1f : (Time.time - _emoteStarted) / EmoteSeconds;
            transform.localScale = t >= 1f ? _baseScale : _baseScale * (1f + 0.35f * Mathf.Sin(t * Mathf.PI));
            ApplyColor();
        }

        /// <summary>
        /// 이모트: 자기 캐릭터(Input Authority)만 보낼 수 있고 모두에게 보입니다. 호출은 생성된 RpcEmote()로 합니다.
        /// 한 번만 보여주면 되는 효과라 Unreliable로 보냅니다.
        /// </summary>
        [Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]
        private void Emote(RpcInfo info)
        {
            LastEmoteFrom = info.Source;
            _emoteStarted = Time.time;
        }

        private void ApplyColor()
        {
            if (_renderer == null || _appliedColor == ColorIndex) return;
            _appliedColor = ColorIndex;
            _renderer.material.color = Color;
        }
    }
}
