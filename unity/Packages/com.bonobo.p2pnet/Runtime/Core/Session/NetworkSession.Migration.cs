using System;

namespace P2PNet
{
    public enum SessionStopReason
    {
        None,

        /// <summary>서버 제어 연결이 끊김(이탈, 강퇴, 타임아웃 포함).</summary>
        Disconnected,

        /// <summary>호스트 마이그레이션 후 제한 시간 안에 새 호스트와 세션을 맞추지 못함.</summary>
        MigrationFailed,

        /// <summary>앱이 세션을 정리함.</summary>
        Disposed,
    }

    /// <summary>
    /// 호스트 마이그레이션 (Core).
    ///
    /// 서버가 HostMigration{newHost, epoch}을 보내면:
    /// - 새 호스트: 마지막으로 받은 스냅샷 상태에서 권위 시뮬레이션을 이어갑니다. Tick은 마지막 스냅샷 Tick + 그 뒤로 흐른 시간만큼
    ///   진행한 값으로 잡아 게임 시간이 끊기지 않게 합니다. 호스트 권한 오브젝트(StateAuthority=None)는 자동으로 넘겨받고,
    ///   이전 호스트가 Input Authority였던 오브젝트는 플래그에 따라 제거하거나 권한을 회수합니다.
    /// - 나머지 클라이언트: 이전 호스트 기준 스냅샷/예측 기록을 버리고 새 호스트에 다시 링크를 맺은 뒤
    ///   Hello(Rejoin)로 세션에 다시 들어갑니다. 새 호스트는 전체 스냅샷을 보냅니다. 오브젝트는 그 사이에도 화면에 남아 있습니다.
    /// - epoch가 바뀌므로 이전 호스트가 보낸 늦은 메시지는 모두 버려집니다.
    /// </summary>
    public sealed partial class NetworkSession
    {
        private bool _hadSession;
        private bool _migrating;
        private double _migrationDeadline;
        private double _lastSnapshotTime;

        /// <summary>마이그레이션 중인지 (클라이언트: 새 호스트와 세션을 다시 맞추는 중).</summary>
        public bool IsMigrating => _migrating;

        public SessionStopReason StopReason { get; private set; }

        /// <summary>호스트 교체 시작: (새 호스트, 이전 호스트).</summary>
        public event Action<PlayerRef, PlayerRef> HostMigrationStarted;

        /// <summary>호스트 교체 완료. 인자는 이 피어가 새 호스트가 됐는지.</summary>
        public event Action<bool> HostMigrationCompleted;

        /// <summary>새 호스트: 마이그레이션 전부터 세션에 있던 클라이언트가 다시 접속함 (ClientJoined 대신 발생).</summary>
        public event Action<PlayerRef> ClientRejoined;

        public event Action<SessionStopReason> Stopped;

        private void OnHostMigrated(PlayerRef newHost, PlayerRef oldHost, uint epoch)
        {
            _helloLink = null;
            _hadSession |= State == SessionState.Running;
            P2PLog.Info($"session: host migration {oldHost} -> {newHost} (epoch {epoch})");
            HostMigrationStarted?.Invoke(newHost, oldHost);

            if (newHost == LocalPlayer)
            {
                PromoteToHost(oldHost);
                return;
            }

            // 이전 호스트 기준 기록은 새 호스트와 맞지 않으므로 버립니다. 오브젝트는 새 전체 스냅샷이 올 때까지 그대로 둡니다.
            _clients.Clear();
            _clientReplication.Clear();
            _predictionHistory.Clear();
            _pendingRpcs.Clear();
            LatestSnapshotTick = Tick.None;
            _migrating = true;
            _migrationDeadline = _time.Now + Settings.MigrationTimeoutSeconds;
            SetState(SessionState.Linking);
        }

        private void PromoteToHost(PlayerRef oldHost)
        {
            // 마지막 스냅샷 이후 흐른 시간만큼 Tick을 진행해서 게임 시간을 이어갑니다.
            Tick continueFrom;
            if (LatestSnapshotTick.IsValid)
            {
                // 일시정지 중이면 시간이 흐르지 않은 것으로 봅니다.
                int elapsed = Paused ? 0 : (int)Math.Floor(Math.Max(0, _time.Now - _lastSnapshotTime) * Settings.TickRate);
                continueFrom = LatestSnapshotTick + Math.Max(1, elapsed);
            }
            else
            {
                continueFrom = Tick.IsValid ? Tick : new Tick(1);
            }

            uint maxId = 0;
            foreach (var entry in Objects.All)
            {
                entry.Predicted = false; // 호스트는 예측하지 않고 권위 시뮬레이션을 합니다.
                if (entry.Id.Raw > maxId) maxId = entry.Id.Raw;
            }
            Objects.EnsureNextId(maxId + 1);

            bool hadSession = _hadSession;
            // 세션에 들어가기 전(참가 중)에 호스트가 된 경우엔 처음 시작하는 것과 같으므로 Started를 냅니다.
            StartAsHost(continueFrom, keepSettings: hadSession);
            ResetSceneTransitionForNewHost();
            CleanupObjectsOf(oldHost);
            _migrating = false;
            P2PLog.Info($"session: promoted to host at {Tick} with {Objects.Count} objects");
            if (hadSession) HostMigrationCompleted?.Invoke(true);
        }

        /// <summary>클라이언트: 새 호스트의 SessionInfo를 받아 세션이 다시 돌기 시작함.</summary>
        private void CompleteMigrationIfNeeded()
        {
            if (!_migrating) return;
            _migrating = false;
            P2PLog.Info($"session: rejoined new host at {Tick}");
            HostMigrationCompleted?.Invoke(false);
        }

        private void CheckMigrationTimeout(double now)
        {
            if (!_migrating || State == SessionState.Running || now < _migrationDeadline) return;
            P2PLog.Warning("session: host migration timed out; leaving the room");
            _migrating = false;
            Stop(SessionStopReason.MigrationFailed);
            Connection.Leave();
        }

        private void Stop(SessionStopReason reason)
        {
            if (State == SessionState.Stopped) return;
            StopReason = reason;
            SetState(SessionState.Stopped);
            Stopped?.Invoke(reason);
        }
    }
}
