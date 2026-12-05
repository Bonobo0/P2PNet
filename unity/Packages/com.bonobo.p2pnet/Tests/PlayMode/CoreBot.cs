using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using NUnit.Framework;

namespace P2PNet.Tests
{
    /// <summary>
    /// PlayMode 통합 테스트용 서버 설정. scripts/unity-test.sh PlayMode --with-server 가 이 주소로 서버를 띄웁니다
    /// (scripts/unity_test.py의 TEST_SERVER_URL/TEST_SERVER_UDP_PORT와 맞춰야 함).
    /// </summary>
    internal static class TestServer
    {
        public const string Url = "http://127.0.0.1:18080";
        public const string AppKey = "dev-app-key";

        private static bool? _available;

        /// <summary>서버가 없으면 테스트를 Ignore로 끝냅니다.</summary>
        public static void Require()
        {
            _available ??= Probe();
            if (!_available.Value)
                Assert.Ignore($"P2PNet test server is not running at {Url}. Run: scripts/unity-test.sh PlayMode --with-server");
        }

        private static bool Probe()
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
                // HttpClient 내부 await는 ConfigureAwait(false)라 메인 스레드에서 기다려도 교착되지 않습니다.
                using var response = client.GetAsync(Url + "/healthz").GetAwaiter().GetResult();
                return response.IsSuccessStatusCode;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Core만 쓰는 헤드리스 피어. Unity NetworkManager와 같은 룸에서 호스트나 클라이언트 역할을 합니다.</summary>
    internal sealed class CoreBot : ISimulation, IObjectSpawner, IRpcHandler, IDisposable
    {
        public const uint MoverPrefabId = 100;
        public const uint GeneratedPrefabId = 101;
        public const string GeneratedType = "P2PNet.Tests.TestGeneratedBehaviour";

        /// <summary>
        /// TestGeneratedBehaviour(생성 코드)와 같은 상태 레이아웃:
        /// [len] varint score, quantized vec3(±100, 0.01), string title(32), u8 team, 4×u8 tint, PlayerRef owner.
        /// </summary>
        public sealed class BotGenerated : INetworkObjectHandler
        {
            private readonly BitReader _slice = new BitReader();
            public int Score;
            public NetVector3 Position;
            public string Title;
            public byte Team;
            public byte[] Tint = new byte[4];
            public PlayerRef Owner;

            public void WriteState(BitWriter writer)
            {
                var inner = BitWriter.Rent();
                try
                {
                    inner.WriteVarInt(Score);
                    inner.WriteQuantizedVector3(Position, -100f, 100f, 0.01f);
                    inner.WriteString(Title, 32);
                    inner.WriteByte(Team);
                    foreach (var b in Tint) inner.WriteByte(b);
                    inner.WritePlayerRef(Owner);
                    writer.WriteBytesWithLength(inner.AsSpan(), SnapshotCodec.MaxObjectStateBytes);
                }
                finally
                {
                    BitWriter.Return(inner);
                }
            }

            public void ReadState(BitReader reader, Tick tick)
            {
                int length = reader.ReadVarUIntBounded(SnapshotCodec.MaxObjectStateBytes);
                reader.ReadSlice(length, _slice);
                Score = (int)_slice.ReadVarInt();
                Position = _slice.ReadQuantizedVector3(-100f, 100f, 0.01f);
                Title = _slice.ReadString(32);
                Team = _slice.ReadByte();
                for (int i = 0; i < 4; i++) Tint[i] = _slice.ReadByte();
                Owner = _slice.ReadPlayerRef();
            }
        }

        public static uint RpcId(string method) => RpcIds.Compute(GeneratedType, method);

        public const uint BodyPrefabId = 102;

        /// <summary>
        /// NetworkTransform(기본 설정) + NetworkRigidbody와 같은 상태 레이아웃:
        /// [len] u8 key, 위치(±512, 0.01), 회전 32비트 / [len] 속도(±64, 0.01), 각속도, bool sleeping.
        /// </summary>
        public sealed class BotBody : INetworkObjectHandler
        {
            private readonly BitReader _slice = new BitReader();
            public byte Key;
            public NetVector3 Position;
            public NetQuaternion Rotation = NetQuaternion.Identity;
            public NetVector3 Velocity;
            public NetVector3 AngularVelocity;
            public bool Sleeping;

            public void WriteState(BitWriter writer)
            {
                var inner = BitWriter.Rent();
                try
                {
                    inner.WriteByte(Key);
                    inner.WriteQuantizedVector3(Position, -512f, 512f, 0.01f);
                    inner.WriteQuaternion(Rotation);
                    writer.WriteBytesWithLength(inner.AsSpan(), SnapshotCodec.MaxObjectStateBytes);
                    inner.Reset();
                    inner.WriteQuantizedVector3(Velocity, -64f, 64f, 0.01f);
                    inner.WriteQuantizedVector3(AngularVelocity, -64f, 64f, 0.01f);
                    inner.WriteBool(Sleeping);
                    writer.WriteBytesWithLength(inner.AsSpan(), SnapshotCodec.MaxObjectStateBytes);
                }
                finally
                {
                    BitWriter.Return(inner);
                }
            }

            public void ReadState(BitReader reader, Tick tick)
            {
                reader.ReadSlice(reader.ReadVarUIntBounded(SnapshotCodec.MaxObjectStateBytes), _slice);
                Key = _slice.ReadByte();
                Position = _slice.ReadQuantizedVector3(-512f, 512f, 0.01f);
                Rotation = _slice.ReadQuaternion();
                reader.ReadSlice(reader.ReadVarUIntBounded(SnapshotCodec.MaxObjectStateBytes), _slice);
                Velocity = _slice.ReadQuantizedVector3(-64f, 64f, 0.01f);
                AngularVelocity = _slice.ReadQuantizedVector3(-64f, 64f, 0.01f);
                Sleeping = _slice.ReadBool();
            }
        }

        /// <summary>호스트일 때: BotBody를 y = 5 + sin(t)로 위아래로 움직입니다.</summary>
        public bool AnimateBodies;

        /// <summary>TestGeneratedBehaviour의 [Rpc] 선언과 같은 정보 (호스트일 때 권한 검사에 씁니다).</summary>
        public readonly Dictionary<uint, RpcMeta> RpcMetas = new Dictionary<uint, RpcMeta>
        {
            [RpcIds.Compute(GeneratedType, "Shout")] = new RpcMeta(RpcSources.All, RpcTargets.All),
            [RpcIds.Compute(GeneratedType, "RequestScore")] = new RpcMeta(RpcSources.InputAuthority, RpcTargets.StateAuthority),
        };

        public readonly List<(uint RpcId, byte[] Args, RpcInfo Info, NetworkId Object)> RpcCalls = new List<(uint, byte[], RpcInfo, NetworkId)>();

        public static byte[] ShoutArgs(string message, int volume)
        {
            var writer = new BitWriter();
            writer.WriteString(message, 256);
            writer.WriteVarInt(volume);
            return writer.ToArray();
        }

        public static byte[] IntArg(int value)
        {
            var writer = new BitWriter();
            writer.WriteVarInt(value);
            return writer.ToArray();
        }

        /// <summary>Shout 인자(string, int)를 풉니다.</summary>
        public static string DecodeShout(byte[] args)
        {
            var reader = new BitReader(args);
            return reader.ReadString(256) + ":" + (int)reader.ReadVarInt();
        }

        public bool SendRpc(NetworkObjectEntry entry, string method, byte[] args) =>
            Session.SendRpc(entry, 0, RpcId(method), RpcMetas[RpcId(method)], args, out _);

        public bool TryGetRpcMeta(NetworkObjectEntry entry, int behaviour, uint rpcId, out RpcMeta meta) => RpcMetas.TryGetValue(rpcId, out meta);

        public void InvokeRpc(NetworkObjectEntry entry, int behaviour, uint rpcId, BitReader args, RpcInfo info)
        {
            var bytes = args.RemainingAlignedSpan().ToArray();
            RpcCalls.Add((rpcId, bytes, info, entry.Id));
            // 호스트일 때 RequestScore는 생성 코드처럼 점수를 올립니다.
            if (rpcId == RpcId("RequestScore") && entry.Handler is BotGenerated generated)
                generated.Score += (int)new BitReader(bytes).ReadVarInt();
        }

        /// <summary>TestMoverBehaviour와 같은 상태 레이아웃: behaviour 하나(길이 접두사) + varint X.</summary>
        public sealed class BotMover : INetworkObjectHandler
        {
            private readonly BitReader _slice = new BitReader();
            public int X;

            public void WriteState(BitWriter writer)
            {
                var inner = BitWriter.Rent();
                try
                {
                    inner.WriteVarInt(X);
                    writer.WriteBytesWithLength(inner.AsSpan(), SnapshotCodec.MaxObjectStateBytes);
                }
                finally
                {
                    BitWriter.Return(inner);
                }
            }

            public void ReadState(BitReader reader, Tick tick)
            {
                int length = reader.ReadVarUIntBounded(SnapshotCodec.MaxObjectStateBytes);
                reader.ReadSlice(length, _slice);
                X = (int)_slice.ReadVarInt();
            }
        }

        private readonly HttpClientTransport _http = new HttpClientTransport();

        private readonly LinkSettings _links;

        public CoreBot(string name, LinkSettings links = null)
        {
            Name = name;
            _links = links ?? new LinkSettings();
            Lobby = new LobbyClient(TestServer.Url, _http);
        }

        public string Name { get; }
        public LobbyClient Lobby { get; }
        public RoomConnection Connection { get; private set; }
        public NetworkSession Session { get; private set; }

        /// <summary>호스트일 때: Hello로 들어온 클라이언트마다 아바타를 스폰합니다.</summary>
        public bool SpawnAvatarsForClients;

        public sbyte InputDx;

        /// <summary>씬 로드 요청을 받으면 바로 "로드 완료"로 답합니다(봇은 실제 씬이 없음).</summary>
        public bool AutoReportScenes = true;

        public readonly List<(string Scene, uint LoadId)> SceneRequests = new List<(string, uint)>();

        public Task LoginAsync() => Lobby.LoginGuestAsync(TestServer.AppKey, DeviceIdentity.NewDeviceId(), Name);

        public void Start(JoinTicketInfo ticket)
        {
            Connection = new RoomConnection(new TransportSettings(), _links);
            Session = new NetworkSession(Connection, new SessionSettings());
            Session.Simulation = this;
            Session.Objects.Spawner = this;
            Session.RpcHandler = this;
            Session.SceneLoadRequested += (scene, loadId) =>
            {
                SceneRequests.Add((scene, loadId));
                if (AutoReportScenes) Session.ReportSceneLoaded(loadId);
            };
            Session.ClientJoined += player =>
            {
                if (SpawnAvatarsForClients) Session.Spawn(MoverPrefabId, new BotMover(), player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
            };
            Session.Objects.Spawned += entry =>
            {
                if (!Session.IsHost) entry.Predicted = Session.HasInputAuthority(entry);
            };
            Connection.Join(ticket);
        }

        /// <summary>호스트: 자기 아바타를 스폰합니다.</summary>
        public NetworkObjectEntry SpawnOwnAvatar() =>
            Session.Spawn(MoverPrefabId, new BotMover(), Session.LocalPlayer, ObjectFlags.DestroyWhenInputAuthorityLeaves);

        public void Update() => Session?.Update();

        public NetworkObjectEntry FindAvatarOf(PlayerRef player)
        {
            if (Session == null) return null;
            foreach (var entry in Session.Objects.All)
                if (entry.Meta.PrefabId == MoverPrefabId && entry.Meta.InputAuthority == player) return entry;
            return null;
        }

        public static int XOf(NetworkObjectEntry entry) => entry?.Handler is BotMover mover ? mover.X : int.MinValue;

        public void WriteInput(Tick tick, BitWriter writer) => new TestMoveInput { Dx = InputDx }.Write(writer);

        public void Simulate(Tick tick)
        {
            foreach (var entry in Session.Objects.All)
            {
                if (entry.Handler is BotBody body && AnimateBodies && Session.HasStateAuthority(entry))
                {
                    body.Position = new NetVector3(0f, 5f + (float)Math.Sin(tick.Raw * 0.1), 0f);
                    continue;
                }
                if (!(entry.Handler is BotMover mover)) continue;
                if (!(Session.HasStateAuthority(entry) || entry.Predicted)) continue;
                if (Session.TryGetInput(entry, out TestMoveInput input)) mover.X += input.Dx;
            }
        }

        public INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta) =>
            meta.PrefabId == GeneratedPrefabId ? new BotGenerated()
            : meta.PrefabId == BodyPrefabId ? new BotBody()
            : (INetworkObjectHandler)new BotMover();

        public NetworkObjectEntry FindByPrefab(uint prefabId)
        {
            if (Session == null) return null;
            foreach (var entry in Session.Objects.All)
                if (entry.Meta.PrefabId == prefabId) return entry;
            return null;
        }

        public void Despawn(NetworkId id, INetworkObjectHandler handler) { }

        public void Dispose()
        {
            try
            {
                Session?.Dispose();
                Connection?.Dispose();
            }
            finally
            {
                _http.Dispose();
            }
        }
    }
}
