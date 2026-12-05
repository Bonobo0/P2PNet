using System;
using System.Collections.Generic;

namespace P2PNet
{
    public enum SessionState
    {
        /// <summary>룸 참가를 기다림.</summary>
        WaitingForRoom,

        /// <summary>클라이언트: 호스트와의 게임 링크(Direct/Relay)를 기다림.</summary>
        Linking,

        /// <summary>클라이언트: Hello를 보내고 SessionInfo를 기다림.</summary>
        Handshaking,

        /// <summary>Tick이 진행 중.</summary>
        Running,

        Stopped,
    }

    /// <summary>세션 트래픽 통계.</summary>
    public sealed class SessionStats
    {
        public long SnapshotPacketsSent;
        public long SnapshotsSent;
        public long SnapshotsReceived;
        public long InputsSent;
        public long InputsReceived;
        public long BytesSent;
        public long BytesReceived;
        public long DroppedStaleEpoch;
        public long DroppedInvalid;
    }

    /// <summary>
    /// Tick 기반 게임 세션. <see cref="IRoomConnection"/>(서버 모드 <see cref="RoomConnection"/>, Steam 모드
    /// <see cref="SteamRoomConnection"/>) 위에서 동작하며 매 프레임 <see cref="Update"/>를 호출해야 합니다.
    ///
    /// 호스트: 고정 스텝으로 Tick을 진행하고, 전송 주기마다 참가한 클라이언트에게 스냅샷을 보냅니다.
    /// 클라이언트: 게임 링크가 생기면 Hello → SessionInfo로 시계를 맞추고, 호스트보다 앞선 Tick을 예측 진행하며
    /// 매 Tick 입력(ClientInput)을 보냅니다. 호스트가 알려주는 입력 도착 여유로 시계 속도를 조정합니다.
    /// </summary>
    public sealed partial class NetworkSession : IDisposable
    {
        private readonly ITimeSource _time;
        private readonly SessionSettings _localSettings;
        private readonly Dictionary<PlayerRef, RemoteClient> _clients = new Dictionary<PlayerRef, RemoteClient>();
        private FixedStepClock _clock;
        private double _lastTime = -1;
        private int _stallTicks;
        private IPeerLink _helloLink;
        private double _helloSentAt = -1;

        /// <summary>호스트가 관리하는 클라이언트별 상태.</summary>
        internal sealed class RemoteClient
        {
            public PlayerRef Player;
            public Tick LatestInputTick;
            public Tick AckedSnapshot;
            public double LastInputTime;

            /// <summary>호스트가 이 클라이언트의 실제 입력을 마지막으로 쓴 Tick.</summary>
            public Tick LastProcessedInput;

            /// <summary>도착한 입력 (Tick별).</summary>
            public readonly InputRing Inputs = new InputRing();

            /// <summary>현재 Tick에 쓰는 입력. 입력이 없는 Tick에는 직전 입력을 그대로 씁니다. 길이 -1 = 아직 없음.</summary>
            public readonly byte[] CurrentInput = new byte[ClientInputCodec.MaxInputBytes];
            public int CurrentInputLength = -1;
        }

        public NetworkSession(IRoomConnection connection, SessionSettings settings = null, ITimeSource time = null)
        {
            Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _localSettings = (settings ?? new SessionSettings()).Clone();
            _localSettings.Validate();
            Settings = _localSettings.Clone();
            _time = time ?? new StopwatchTimeSource();
            TimeSync = new ClientTimeSync(Settings);
            Interpolation = new InterpolationClock(Settings);
            _clock = new FixedStepClock(Settings.TickRate, Settings.MaxTicksPerUpdate);

            var control = connection.Control;
            control.Joined += OnJoined;
            control.MemberLeft += OnMemberLeft;
            control.HostMigrated += OnHostMigrated;
            control.Closed += OnDisconnected;
            connection.Links.LinkChanged += OnLinkChanged;
            connection.Links.Received += OnReceived;
            if (control.Room != null) OnJoined(control.Room);
        }

        public IRoomConnection Connection { get; }

        /// <summary>현재 세션 설정. 클라이언트는 호스트의 TickRate/SendRate를 따릅니다.</summary>
        public SessionSettings Settings { get; private set; }

        public SessionState State { get; private set; } = SessionState.WaitingForRoom;
        public bool IsHost => Connection.IsHost;
        public bool IsRunning => State == SessionState.Running;
        public PlayerRef LocalPlayer => Connection.LocalPlayer;

        /// <summary>현재 시뮬레이션 Tick. 호스트는 권위 Tick, 클라이언트는 예측 Tick입니다.</summary>
        public Tick Tick { get; private set; }

        /// <summary>
        /// 게임 일시정지: Tick이 진행되지 않습니다(시뮬레이션, 물리, 입력 전송, 스냅샷 전송, 보간 모두 멈춤). 네트워크 이벤트
        /// 처리와 시간 제한 검사는 계속합니다. 재개할 때 멈춘 동안의 시간은 따라잡지 않고 그 Tick부터 이어 갑니다.
        /// 모든 피어가 같이 켜고 꺼야 합니다(게임 쪽에서 룸 메타데이터 등으로 맞춤). 기본값 false.
        /// </summary>
        public bool Paused { get; set; }

        public double DeltaTime => Settings.DeltaTime;

        /// <summary>현재 Tick과 다음 Tick 사이 진행률 (렌더 보간용).</summary>
        public double LocalAlpha => _clock.Alpha;

        public ClientTimeSync TimeSync { get; private set; }
        public InterpolationClock Interpolation { get; private set; }

        /// <summary>클라이언트: 완전히 받은 최신 스냅샷 Tick.</summary>
        public Tick LatestSnapshotTick { get; private set; }

        public SessionStats Stats { get; } = new SessionStats();

        /// <summary>세션 시계 (테스트/진단용).</summary>
        public double Now => _time.Now;

        /// <summary>Tick 진행이 시작됨 (호스트: 룸 참가 직후, 클라이언트: SessionInfo 수신 후).</summary>
        public event Action Started;

        /// <summary>순방향 Tick 하나를 시뮬레이션함.</summary>
        public event Action<Tick> TickSimulated;

        /// <summary>호스트: 클라이언트가 세션에 참가함(Hello 수신).</summary>
        public event Action<PlayerRef> ClientJoined;

        /// <summary>클라이언트: 스냅샷 수신 (헤더).</summary>
        public event Action<SnapshotHeader> SnapshotReceived;

        public event Action<SessionState> StateChanged;

        /// <summary>호스트: 세션에 참가한 클라이언트.</summary>
        public IEnumerable<PlayerRef> JoinedClients => _clients.Keys;

        /// <summary>호스트: 클라이언트의 현재 입력 도착 여유. 모르면 null.</summary>
        public int? GetInputMargin(PlayerRef player) =>
            _clients.TryGetValue(player, out var c) && c.LatestInputTick.IsValid ? c.LatestInputTick - Tick : (int?)null;

        /// <summary>매 프레임 호출: 네트워크 이벤트 처리 → Tick 진행 → 메시지 전송.</summary>
        public void Update()
        {
            double now = _time.Now;
            double elapsed = _lastTime < 0 ? 0 : now - _lastTime;
            _lastTime = now;
            Connection.Poll();
            CheckMigrationTimeout(now);
            CheckSceneTimeout(now);

            if (State != SessionState.Running) return;
            if (Paused) return;   // 멈춘 시간은 _clock에 쌓이지 않습니다(위에서 _lastTime만 갱신).
            if (IsHost)
            {
                int ticks = _clock.Advance(elapsed);
                for (int i = 0; i < ticks; i++) StepHost();
            }
            else
            {
                int ticks = _clock.Advance(elapsed, TimeSync.TimeScale);
                if (_stallTicks > 0)
                {
                    int skip = Math.Min(ticks, _stallTicks);
                    ticks -= skip;
                    _stallTicks -= skip;
                }
                for (int i = 0; i < ticks; i++) StepClient();
                Interpolation.Advance(now);
                DeliverPendingRpcs(); // 오래 보관한 RPC 만료
            }
        }

        public void Dispose()
        {
            var control = Connection.Control;
            control.Joined -= OnJoined;
            control.MemberLeft -= OnMemberLeft;
            control.HostMigrated -= OnHostMigrated;
            control.Closed -= OnDisconnected;
            Connection.Links.LinkChanged -= OnLinkChanged;
            Connection.Links.Received -= OnReceived;
            Stop(SessionStopReason.Disposed);
        }

        // ---- Tick ----

        private void StepHost()
        {
            Tick += 1;
            SimulateHostTick();
            TickSimulated?.Invoke(Tick);
            if (Tick.Raw % Settings.SendIntervalTicks == 0) SendSnapshots();
        }

        private void StepClient()
        {
            Tick += 1;
            PredictedTick = Tick;
            SimulateClientTick();
            TickSimulated?.Invoke(Tick);
            SendInput();
            SendClientObjectStates();
        }

        private void SendSnapshots()
        {
            var world = _hostReplication.Capture(Tick, Objects.NextNetworkId, Objects.All);
            uint epoch = Connection.Control.Epoch;
            foreach (var client in _clients.Values)
            {
                var template = new SnapshotHeader
                {
                    Tick = Tick,
                    InputMargin = client.LatestInputTick.IsValid ? client.LatestInputTick - Tick : SnapshotHeader.UnknownMargin,
                    LastProcessedInput = client.LastProcessedInput,
                    NextNetworkId = Objects.NextNetworkId,
                };
                var packets = _hostReplication.Build(world, client.AckedSnapshot, template, epoch, ProtocolLimits.MaxGamePacketBytes);
                foreach (var packet in packets)
                {
                    if (!Connection.Links.Send(client.Player, packet, Delivery.Unreliable)) break;
                    Stats.SnapshotPacketsSent++;
                    Stats.BytesSent += packet.Length;
                }
                Stats.SnapshotsSent++;
            }
        }

        private void SendInput()
        {
            var room = Connection.Room;
            if (room == null) return;
            var writer = BitWriter.Rent();
            try
            {
                WriteInputPacket(writer);
                if (Connection.Links.Send(room.Host, writer.AsSpan(), Delivery.Unreliable))
                {
                    Stats.InputsSent++;
                    Stats.BytesSent += writer.ByteLength;
                }
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        // ---- 수신 ----

        private void OnReceived(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
        {
            if (!System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var segment)) return;
            try
            {
                var reader = new BitReader(segment.Array, segment.Offset, segment.Count);
                var header = MessageHeader.Read(reader);
                if (header.Epoch != Connection.Control.Epoch)
                {
                    Stats.DroppedStaleEpoch++;
                    return;
                }
                Stats.BytesReceived += segment.Count;
                switch (header.Type)
                {
                    case MessageType.Hello when IsHost:
                        HandleHello(from, HelloMessage.Read(reader));
                        break;
                    case MessageType.SessionInfo when !IsHost:
                        HandleSessionInfo(SessionInfoMessage.Read(reader));
                        break;
                    case MessageType.Snapshot when !IsHost:
                        HandleSnapshot(SnapshotHeader.Read(reader), reader);
                        break;
                    case MessageType.ClientInput when IsHost:
                        HandleClientInput(from, ClientInputHeader.Read(reader), reader);
                        break;
                    case MessageType.ClientObjectState when IsHost && _clients.ContainsKey(from):
                        HandleClientObjectState(from, reader);
                        break;
                    case MessageType.AuthorityRequest when IsHost && _clients.ContainsKey(from):
                        HandleAuthorityRequest(from, AuthorityRequestMessage.Read(reader));
                        break;
                    case MessageType.Rpc:
                        HandleRpc(from, RpcHeader.Read(reader), reader);
                        break;
                    case MessageType.SceneLoad when !IsHost && Connection.Room != null && from == Connection.Room.Host:
                        HandleSceneLoad(reader);
                        break;
                    case MessageType.SceneReady when IsHost && _clients.ContainsKey(from):
                        HandleSceneReady(from, reader);
                        break;
                }
            }
            catch (ProtocolException ex)
            {
                Stats.DroppedInvalid++;
                P2PLog.Debug($"invalid game message from {from}: {ex.Message}");
            }
        }

        private void HandleHello(PlayerRef from, HelloMessage hello)
        {
            if (State != SessionState.Running) return;
            if (!_clients.ContainsKey(from))
            {
                _clients[from] = new RemoteClient { Player = from };
                P2PLog.Info($"session: {from} {(hello.IsRejoin ? "rejoined" : "joined")} at {Tick}");
                if (hello.IsRejoin) ClientRejoined?.Invoke(from);
                else ClientJoined?.Invoke(from);
            }
            // 중복 Hello(링크 교체 후 재전송)에도 SessionInfo를 다시 보냅니다.
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.SessionInfo, Connection.Control.Epoch).Write(writer);
                new SessionInfoMessage
                {
                    TickRate = Settings.TickRate,
                    SendRate = Settings.SendRate,
                    HostTick = Tick,
                    SceneLoadId = SceneLoadId,
                    SceneName = SceneName,
                }.Write(writer);
                Connection.Links.Send(from, writer.AsSpan(), Delivery.ReliableOrdered);
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        private void HandleSessionInfo(SessionInfoMessage info)
        {
            if (State != SessionState.Handshaking && State != SessionState.Running) return;
            if (State == SessionState.Running) return; // 재전송된 SessionInfo는 무시(시계는 피드백으로 유지)

            ApplyHostRates(info.TickRate, info.SendRate);
            // Hello → SessionInfo 왕복 시간을 초기 RTT로 씁니다(링크 RTT는 연결 직후 아직 측정 전일 수 있음).
            double rtt = _helloSentAt >= 0 ? _time.Now - _helloSentAt : (Connection.Links.HostLink?.RttMs ?? 0) / 1000.0;
            Tick = TimeSync.InitialTick(info.HostTick, rtt);
            _clock.Reset();
            _stallTicks = 0;
            LatestSnapshotTick = Tick.None;
            _clientReplication.Clear();
            _localInputs.Clear();
            _predictionHistory.Clear();
            PredictedTick = Tick;
            Interpolation.Reset();
            P2PLog.Info($"session: started at predicted {Tick} (host {info.HostTick}, rtt {rtt * 1000:0}ms)");
            SetState(SessionState.Running);
            if (!_hadSession)
            {
                _hadSession = true;
                Started?.Invoke();
            }
            CompleteMigrationIfNeeded();
            ApplySessionScene(info);
        }

        private void HandleSnapshot(SnapshotHeader header, BitReader reader)
        {
            if (State != SessionState.Running) return;
            if (header.Tick <= LatestSnapshotTick) return; // 늦게 온/중복 스냅샷
            reader.AlignToByte();
            var world = _clientReplication.Accept(header, reader.RemainingAlignedSpan());
            if (world == null) return; // 파트를 더 기다리거나 베이스라인이 없음
            Objects.ApplyWorld(world, LocalPlayer);
            Reconcile(header.Tick);
            LatestSnapshotTick = header.Tick;
            Stats.SnapshotsReceived++;
            double now = _time.Now;
            _lastSnapshotTime = now;
            Interpolation.OnSnapshot(header.Tick, now);
            if (header.HasMargin)
            {
                double rtt = (Connection.Links.HostLink?.RttMs ?? 0) / 1000.0;
                int correction = TimeSync.OnFeedback(header.InputMargin, now, rtt);
                if (correction > 0) Tick += correction;
                else if (correction < 0) _stallTicks = -correction;
                if (correction != 0) P2PLog.Info($"session: time resync {correction:+#;-#;0} ticks (margin {header.InputMargin})");
            }
            SnapshotReceived?.Invoke(header);
            DeliverPendingRpcs();
        }

        private void HandleClientInput(PlayerRef from, ClientInputHeader header, BitReader reader)
        {
            if (!_clients.TryGetValue(from, out var client)) return;
            Stats.InputsReceived++;
            if (header.ClientTick > client.LatestInputTick) client.LatestInputTick = header.ClientTick;
            if (header.AckSnapshot > client.AckedSnapshot && header.AckSnapshot <= Tick) client.AckedSnapshot = header.AckSnapshot;
            client.LastInputTime = _time.Now;
            HandleClientInputBody(client, header, reader);
        }

        // ---- 상태 전환 ----

        private void OnJoined(RoomView room)
        {
            if (room.IsHost) StartAsHost(Tick.IsValid ? Tick : new Tick(1));
            else
            {
                SetState(SessionState.Linking);
                if (Connection.Links.HostLink != null) SendHello(Connection.Links.HostLink);
            }
        }

        /// <param name="keepSettings">마이그레이션: 이전 호스트의 TickRate/SendRate를 그대로 씁니다(게임 시간 단위 유지).</param>
        private void StartAsHost(Tick startTick, bool keepSettings = false)
        {
            if (!keepSettings) Settings = _localSettings.Clone();
            TimeSync = new ClientTimeSync(Settings);
            Interpolation = new InterpolationClock(Settings);
            _clock = new FixedStepClock(Settings.TickRate, Settings.MaxTicksPerUpdate);
            _clients.Clear();
            _stallTicks = 0;
            _hostReplication.Clear();
            Tick = startTick;
            SetState(SessionState.Running);
            // Started는 세션에 처음 들어갔을 때만 냅니다(마이그레이션은 HostMigrationCompleted로 알림).
            if (!_hadSession)
            {
                _hadSession = true;
                Started?.Invoke();
            }
        }

        private void OnLinkChanged(PlayerRef remote, IPeerLink link)
        {
            var room = Connection.Room;
            if (IsHost || room == null || remote != room.Host || link == null) return;
            if (State == SessionState.Linking || State == SessionState.Handshaking || !ReferenceEquals(link, _helloLink))
                SendHello(link);
        }

        private void SendHello(IPeerLink link)
        {
            _helloLink = link;
            _helloSentAt = _time.Now;
            if (State == SessionState.Linking) SetState(SessionState.Handshaking);
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.Hello, Connection.Control.Epoch).Write(writer);
                new HelloMessage { Flags = _hadSession ? HelloMessage.FlagRejoin : (byte)0 }.Write(writer);
                link.Send(writer.AsSpan(), Delivery.ReliableOrdered);
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        private void OnMemberLeft(PlayerRef player, LeaveReason reason)
        {
            _clients.Remove(player);
            SceneMemberLeft(player);
            CleanupObjectsOf(player);
        }

        private void OnDisconnected(DisconnectCode code) => Stop(SessionStopReason.Disconnected);

        private void ApplyHostRates(int tickRate, int sendRate)
        {
            if (tickRate == Settings.TickRate && sendRate == Settings.SendRate) return;
            var settings = _localSettings.Clone();
            settings.TickRate = tickRate;
            settings.SendRate = sendRate;
            Settings = settings;
            TimeSync = new ClientTimeSync(Settings);
            Interpolation = new InterpolationClock(Settings);
            _clock = new FixedStepClock(Settings.TickRate, Settings.MaxTicksPerUpdate);
        }

        private void SetState(SessionState state)
        {
            if (State == state) return;
            State = state;
            StateChanged?.Invoke(state);
        }
    }
}
