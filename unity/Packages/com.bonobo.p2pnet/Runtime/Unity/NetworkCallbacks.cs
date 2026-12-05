using System;
using UnityEngine;

namespace P2PNet
{
    /// <summary>세션이 끝난 이유.</summary>
    public enum ShutdownReason
    {
        /// <summary>앱이 <see cref="NetworkManager.Shutdown"/>을 호출함.</summary>
        Requested,

        /// <summary>서버 연결이 끊김(네트워크 오류, 타임아웃).</summary>
        Disconnected,

        /// <summary>호스트가 강퇴함.</summary>
        Kicked,

        /// <summary>서버가 종료됨.</summary>
        ServerShutdown,

        /// <summary>호스트 마이그레이션 후 새 호스트와 세션을 맞추지 못함.</summary>
        MigrationFailed,

        /// <summary>같은 계정(같은 기기 ID)의 다른 연결이 이 룸에 들어와서 이 연결을 대신함.</summary>
        Replaced,
    }

    /// <summary>룸 참가(연결, 링크, 핸드셰이크)가 실패함.</summary>
    public sealed class NetworkConnectException : Exception
    {
        /// <summary>서버가 알려준 연결 거부/종료 코드. 모르면 None.</summary>
        public DisconnectCode Code { get; }

        public NetworkConnectException(string message, DisconnectCode code = DisconnectCode.None, Exception inner = null)
            : base(message, inner)
        {
            Code = code;
        }
    }

    /// <summary>
    /// 세션 콜백. NetworkManager와 같은 GameObject에 있는 컴포넌트는 자동 등록되고,
    /// 그 밖에는 <see cref="NetworkManager.AddCallbacks"/>로 등록합니다. 모든 콜백은 메인 스레드에서 호출됩니다.
    /// </summary>
    public interface INetworkCallbacks
    {
        /// <summary>세션 Tick이 돌기 시작함 (호스트: 룸 생성 직후, 클라이언트: 호스트와 핸드셰이크 완료 후).</summary>
        void OnSessionStarted(NetworkManager runner);

        /// <summary>
        /// 플레이어가 룸에 있음. 세션 시작 시 이미 있던 멤버(자신 포함)와 이후 들어온 멤버마다 한 번 호출됩니다.
        /// 호스트 마이그레이션으로는 다시 호출되지 않습니다. 플레이어 캐릭터 스폰은 보통 여기서 호스트가 합니다.
        /// </summary>
        void OnPlayerJoined(NetworkManager runner, PlayerRef player);

        void OnPlayerLeft(NetworkManager runner, PlayerRef player);

        /// <summary>로컬 플레이어의 이번 Tick 입력을 <paramref name="input"/>에 넣습니다(순방향 Tick마다).</summary>
        void OnInput(NetworkManager runner, NetworkInputSink input);

        /// <summary>호스트 마이그레이션이 끝남. becameHost면 이 피어가 새 호스트입니다.</summary>
        void OnHostMigrated(NetworkManager runner, bool becameHost);

        /// <summary>시작된 세션이 끝남. 스폰된 네트워크 오브젝트는 이미 정리되었습니다.</summary>
        void OnShutdown(NetworkManager runner, ShutdownReason reason);

        /// <summary>이 피어가 네트워크 씬을 다 로드했고, 씬에 배치된 NetworkObject가 네트워크에 연결됨.</summary>
        void OnSceneLoaded(NetworkManager runner, string scene);

        /// <summary>호스트: 모든 플레이어가 씬을 로드함(또는 제한 시간 초과). 새 씬에서 캐릭터를 스폰하기 좋은 시점입니다.</summary>
        void OnSceneReady(NetworkManager runner, string scene);

        /// <summary>로그인, 룸 생성/참가, 연결 중 하나가 실패함(<see cref="LobbyException"/> 또는 <see cref="NetworkConnectException"/>).</summary>
        void OnConnectFailed(NetworkManager runner, Exception error);
    }

    /// <summary>필요한 콜백만 override하는 MonoBehaviour 기반 클래스.</summary>
    public abstract class NetworkCallbacks : MonoBehaviour, INetworkCallbacks
    {
        public virtual void OnSessionStarted(NetworkManager runner) { }
        public virtual void OnPlayerJoined(NetworkManager runner, PlayerRef player) { }
        public virtual void OnPlayerLeft(NetworkManager runner, PlayerRef player) { }
        public virtual void OnInput(NetworkManager runner, NetworkInputSink input) { }
        public virtual void OnHostMigrated(NetworkManager runner, bool becameHost) { }
        public virtual void OnShutdown(NetworkManager runner, ShutdownReason reason) { }
        public virtual void OnSceneLoaded(NetworkManager runner, string scene) { }
        public virtual void OnSceneReady(NetworkManager runner, string scene) { }
        public virtual void OnConnectFailed(NetworkManager runner, Exception error) { }
    }

    /// <summary>
    /// <see cref="INetworkCallbacks.OnInput"/>에서 로컬 입력을 넣는 곳. 마지막 <see cref="Set{T}"/> 값이 이번 Tick 입력이 됩니다.
    /// 입력은 최대 <see cref="ClientInputCodec.MaxInputBytes"/>바이트입니다.
    /// </summary>
    public sealed class NetworkInputSink
    {
        private readonly BitWriter _writer = new BitWriter(ClientInputCodec.MaxInputBytes);

        /// <summary>입력을 만드는 Tick.</summary>
        public Tick Tick { get; private set; }

        public bool HasInput { get; private set; }

        public void Set<T>(T input) where T : struct, INetworkInput
        {
            _writer.Reset();
            input.Write(_writer);
            if (_writer.ByteLength > ClientInputCodec.MaxInputBytes)
            {
                _writer.Reset();
                HasInput = false;
                throw new InvalidOperationException($"{typeof(T).Name} is larger than {ClientInputCodec.MaxInputBytes} bytes");
            }
            HasInput = true;
        }

        internal void Begin(Tick tick)
        {
            Tick = tick;
            _writer.Reset();
            HasInput = false;
        }

        internal ReadOnlySpan<byte> Bytes => _writer.AsSpan();
    }
}
