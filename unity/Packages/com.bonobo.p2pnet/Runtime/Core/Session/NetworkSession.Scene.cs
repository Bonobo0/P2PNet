using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 네트워크 씬 전환.
    ///
    /// - 호스트가 <see cref="LoadScene"/>을 부르면 loadId를 올리고 모든 클라이언트에 SceneLoad를 보내고, 자기에게도
    ///   <see cref="SceneLoadRequested"/>를 냅니다. 각 피어는 씬을 로드한 뒤 <see cref="ReportSceneLoaded"/>를 부릅니다
    ///   (클라이언트는 SceneReady를 보냄). 호스트는 자신과 당시 세션의 모든 클라이언트가 준비되면(또는 제한 시간이 지나면)
    ///   <see cref="SceneReady"/>를 냅니다.
    /// - 늦게 참가한 클라이언트는 SessionInfo로 현재 씬을 받고 같은 이벤트로 로드합니다.
    /// - 전환 중에도 Tick과 스냅샷은 계속 돕니다(시계 동기화 유지). 씬 전환 중 처리(오브젝트 보존/파괴)는 Unity 계층이 맡습니다.
    /// - 씬 정보는 모든 피어가 들고 있어서 호스트 마이그레이션 뒤에도 새 호스트가 이어받습니다.
    /// </summary>
    public sealed partial class NetworkSession
    {
        private readonly HashSet<PlayerRef> _sceneWaiting = new HashSet<PlayerRef>();
        private bool _hostSceneLoaded = true;
        private bool _sceneReadyRaised = true;
        private double _sceneDeadline;

        /// <summary>씬 전환을 기다리는 최대 시간(초). 넘기면 준비되지 않은 클라이언트가 있어도 SceneReady를 냅니다.</summary>
        public double SceneReadyTimeoutSeconds { get; set; } = 30;

        /// <summary>현재 네트워크 씬 이름. 비어 있으면 네트워크 씬 없음.</summary>
        public string SceneName { get; private set; } = string.Empty;

        /// <summary>현재 씬 로드 번호(호스트가 씬을 바꿀 때마다 1씩 오름). 0이면 없음.</summary>
        public uint SceneLoadId { get; private set; }

        /// <summary>호스트: 씬 전환 중(아직 모두 준비되지 않음).</summary>
        public bool IsSceneTransitioning => IsHost && !_sceneReadyRaised;

        /// <summary>모든 피어: 씬을 로드해야 함 (씬 이름, loadId). 호스트는 LoadScene 직후, 클라이언트는 SceneLoad/SessionInfo를 받을 때.</summary>
        public event Action<string, uint> SceneLoadRequested;

        /// <summary>호스트: 모든 피어가 씬을 로드함 (또는 제한 시간 초과) (씬 이름, loadId).</summary>
        public event Action<string, uint> SceneReady;

        /// <summary>
        /// 호스트: 세션 시작 시 현재 씬을 네트워크 씬으로 정합니다(클라이언트에 보내지 않음, 나중에 참가하는 클라이언트는 SessionInfo로 받음).
        /// </summary>
        public void SetInitialScene(string scene)
        {
            if (!IsHost) throw new InvalidOperationException("only the host sets the network scene");
            if (string.IsNullOrEmpty(scene) || SceneLoadId != 0) return;
            SceneName = scene;
            SceneLoadId = 1;
            _hostSceneLoaded = true;
            _sceneReadyRaised = true;
        }

        /// <summary>호스트: 모든 피어를 새 씬으로 옮깁니다.</summary>
        public uint LoadScene(string scene)
        {
            if (!IsHost) throw new InvalidOperationException("only the host can load a network scene");
            if (!IsRunning) throw new InvalidOperationException("the session is not running");
            if (string.IsNullOrEmpty(scene)) throw new ArgumentException("scene is required", nameof(scene));
            SceneLoadId += 1;
            SceneName = scene;
            _hostSceneLoaded = false;
            _sceneReadyRaised = false;
            _sceneDeadline = _time.Now + SceneReadyTimeoutSeconds;
            _sceneWaiting.Clear();
            foreach (var client in _clients.Keys) _sceneWaiting.Add(client);

            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.SceneLoad, Connection.Control.Epoch).Write(writer);
                SceneMessages.WriteLoad(writer, SceneLoadId, scene);
                foreach (var client in _clients.Keys) Connection.Links.Send(client, writer.AsSpan(), Delivery.ReliableOrdered);
            }
            finally
            {
                BitWriter.Return(writer);
            }
            P2PLog.Info($"session: loading scene '{scene}' (load {SceneLoadId}) for {_sceneWaiting.Count} clients");
            SceneLoadRequested?.Invoke(scene, SceneLoadId);
            return SceneLoadId;
        }

        /// <summary>이 피어가 씬을 다 로드함. 클라이언트는 호스트에 SceneReady를 보냅니다.</summary>
        public void ReportSceneLoaded(uint loadId)
        {
            if (loadId != SceneLoadId || loadId == 0) return;
            if (IsHost)
            {
                _hostSceneLoaded = true;
                CheckSceneReady(timedOut: false);
                return;
            }
            var room = Connection.Room;
            if (room == null) return;
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.SceneReady, Connection.Control.Epoch).Write(writer);
                writer.WriteVarUInt(loadId);
                Connection.Links.Send(room.Host, writer.AsSpan(), Delivery.ReliableOrdered);
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        private void HandleSceneLoad(BitReader reader)
        {
            SceneMessages.ReadLoad(reader, out uint loadId, out string scene);
            if (State != SessionState.Running || loadId == SceneLoadId) return;
            SceneLoadId = loadId;
            SceneName = scene;
            SceneLoadRequested?.Invoke(scene, loadId);
        }

        private void HandleSceneReady(PlayerRef from, BitReader reader)
        {
            uint loadId = reader.ReadVarUInt32();
            if (loadId != SceneLoadId) return;
            if (_sceneWaiting.Remove(from)) CheckSceneReady(timedOut: false);
        }

        /// <summary>클라이언트: SessionInfo로 받은 현재 씬을 적용합니다(늦게 참가, 마이그레이션 뒤 재접속).</summary>
        private void ApplySessionScene(SessionInfoMessage info)
        {
            if (info.SceneLoadId == 0 || string.IsNullOrEmpty(info.SceneName)) return;
            bool changed = info.SceneLoadId != SceneLoadId || info.SceneName != SceneName;
            SceneLoadId = info.SceneLoadId;
            SceneName = info.SceneName;
            // 같은 씬이어도 이벤트를 냅니다. 받는 쪽이 이미 로드했으면 바로 ReportSceneLoaded로 답합니다.
            if (changed || !_hadSceneEvent)
            {
                _hadSceneEvent = true;
                SceneLoadRequested?.Invoke(SceneName, SceneLoadId);
            }
        }

        private bool _hadSceneEvent;

        private void SceneMemberLeft(PlayerRef player)
        {
            if (_sceneWaiting.Remove(player)) CheckSceneReady(timedOut: false);
        }

        private void CheckSceneTimeout(double now)
        {
            if (!IsHost || _sceneReadyRaised || now < _sceneDeadline) return;
            P2PLog.Warning($"session: scene '{SceneName}' timed out waiting for {_sceneWaiting.Count} clients");
            _sceneWaiting.Clear();
            _hostSceneLoaded = true;
            CheckSceneReady(timedOut: true);
        }

        private void CheckSceneReady(bool timedOut)
        {
            if (_sceneReadyRaised || !_hostSceneLoaded || (_sceneWaiting.Count > 0 && !timedOut)) return;
            _sceneReadyRaised = true;
            SceneReady?.Invoke(SceneName, SceneLoadId);
        }

        /// <summary>새 호스트: 씬 전환 대기 상태를 정리합니다(마이그레이션 전 전환은 완료된 것으로 봄).</summary>
        private void ResetSceneTransitionForNewHost()
        {
            _sceneWaiting.Clear();
            _hostSceneLoaded = true;
            _sceneReadyRaised = true;
        }
    }
}
