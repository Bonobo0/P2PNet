namespace P2PNet.Cli;

/// <summary>
/// CLI 데모 월드.
/// - Mover(prefab 1): 호스트가 원을 그리며 움직이는 오브젝트 (/spawn N). 클라이언트는 보간해서 봅니다.
/// - Avatar(prefab 2): 클라이언트가 참가하면 호스트가 하나씩 만들어 줍니다. 그 클라이언트가 입력으로 조작하고 예측합니다.
///   /move -1|0|1 로 방향을 바꾸거나 --bot으로 자동 입력을 줍니다.
/// </summary>
public sealed class ToyWorld : IObjectSpawner, ISimulation
{
    public const uint MoverPrefab = 1;
    public const uint AvatarPrefab = 2;

    private sealed class Mover : INetworkObjectHandler
    {
        public int Phase;
        public NetVector3 Position;

        public void WriteState(BitWriter writer)
        {
            writer.WriteVarInt(Phase);
            writer.WriteQuantizedVector3(Position, -512f, 512f, 0.01f);
        }

        public void ReadState(BitReader reader, Tick tick)
        {
            Phase = (int)reader.ReadVarInt();
            Position = reader.ReadQuantizedVector3(-512f, 512f, 0.01f);
        }

        public static NetVector3 Decode(byte[] state)
        {
            var reader = new BitReader(state);
            reader.ReadVarInt();
            return reader.ReadQuantizedVector3(-512f, 512f, 0.01f);
        }
    }

    /// <summary>정수 좌표 캐릭터(결정적): 호스트와 클라이언트 시뮬레이션이 같은 결과를 냅니다.</summary>
    private sealed class Avatar : INetworkObjectHandler
    {
        public int X;

        public void WriteState(BitWriter writer) => writer.WriteVarInt(X);
        public void ReadState(BitReader reader, Tick tick) => X = (int)reader.ReadVarInt();
    }

    private struct MoveInput : INetworkInput
    {
        public sbyte Dx;
        public void Write(BitWriter writer) => writer.WriteByte((byte)Dx);
        public void Read(BitReader reader) => Dx = (sbyte)reader.ReadByte();
    }

    private readonly NetworkSession _session;
    private readonly bool _bot;
    private readonly List<Mover> _hosted = [];
    private sbyte _manualDx;
    private long _lastBytes;
    private DateTime _lastSample = DateTime.UtcNow;

    public ToyWorld(NetworkSession session, bool bot)
    {
        _session = session;
        _bot = bot;
        session.Objects.Spawner = this;
        session.Simulation = this;
        session.ClientJoined += player =>
        {
            session.Spawn(AvatarPrefab, new Avatar(), inputAuthority: player, flags: ObjectFlags.DestroyWhenInputAuthorityLeaves);
            Console.WriteLine($"[objects] spawned avatar for {player}");
        };
        session.Objects.Spawned += e =>
        {
            if (session.IsHost) return;
            e.Predicted = session.HasInputAuthority(e);
            if (e.Meta.PrefabId == AvatarPrefab) Console.WriteLine($"[objects] + {e.Id} avatar of {e.Meta.InputAuthority}{(e.Predicted ? " (yours, predicted)" : "")}");
        };
    }

    public void SetDirection(sbyte dx) => _manualDx = dx;

    public void SpawnMovers(int count)
    {
        if (!_session.IsHost)
        {
            Console.WriteLine("only the host can spawn");
            return;
        }
        for (int i = 0; i < count; i++)
        {
            var mover = new Mover { Phase = _hosted.Count };
            _hosted.Add(mover);
            _session.Spawn(MoverPrefab, mover);
        }
        Console.WriteLine($"[objects] spawned {count} movers, total {_session.Objects.Count}");
    }

    public void DespawnMovers()
    {
        if (!_session.IsHost) return;
        foreach (var entry in _session.Objects.All.Where(e => e.Meta.PrefabId == MoverPrefab).ToList()) _session.Despawn(entry.Id);
        _hosted.Clear();
        Console.WriteLine("[objects] despawned movers");
    }

    // ---- ISimulation ----

    public void WriteInput(Tick tick, BitWriter writer)
    {
        sbyte dx = _bot ? (sbyte)((tick.Raw / 30) % 3 - 1) : _manualDx;
        new MoveInput { Dx = dx }.Write(writer);
    }

    public void Simulate(Tick tick)
    {
        foreach (var entry in _session.Objects.All)
        {
            if (entry.Handler is Avatar avatar && (_session.HasStateAuthority(entry) || entry.Predicted) &&
                _session.TryGetInput<MoveInput>(entry, out var input))
            {
                avatar.X += input.Dx * 10;
            }
            else if (entry.Handler is Mover mover && _session.HasStateAuthority(entry))
            {
                float angle = tick.Raw * 0.05f + mover.Phase;
                mover.Position = new NetVector3(MathF.Cos(angle) * 10, mover.Phase * 0.5f, MathF.Sin(angle) * 10);
            }
        }
    }

    // ---- 출력 ----

    public void Print()
    {
        var now = DateTime.UtcNow;
        long bytes = _session.IsHost ? _session.Stats.BytesSent : _session.Stats.BytesReceived;
        double rate = (bytes - _lastBytes) / Math.Max(0.001, (now - _lastSample).TotalSeconds) / 1024;
        _lastBytes = bytes;
        _lastSample = now;
        Console.WriteLine($"[objects] {_session.Objects.Count} objects, {(_session.IsHost ? "sent" : "received")} {rate:0.0} KB/s" +
                          (_session.IsHost ? $" (full {_session.FullSnapshotsSent}, delta {_session.DeltaSnapshotsSent})" : $", render tick {_session.Interpolation.RenderTick:0.0}"));
        foreach (var entry in _session.Objects.All.Where(e => e.Handler is Avatar))
            Console.WriteLine($"  {entry.Id} avatar of {entry.Meta.InputAuthority}: X={((Avatar)entry.Handler).X}{(entry.Predicted ? $" (predicted at {_session.Tick}, authoritative X={AuthoritativeX(entry)} at {entry.LatestStateTick})" : "")}");
        if (_session.IsHost) return;
        foreach (var entry in _session.Objects.All.Where(e => e.Meta.PrefabId == MoverPrefab).Take(3))
        {
            if (!entry.TryGetInterpolation(_session.Interpolation.RenderTick, out var from, out var to, out float alpha)) continue;
            var position = NetVector3.Lerp(Mover.Decode(from.State), Mover.Decode(to.State), alpha);
            Console.WriteLine($"  {entry.Id} interpolated {position} between {from.Tick} and {to.Tick} (alpha {alpha:0.00})");
        }
    }

    private static int AuthoritativeX(NetworkObjectEntry entry) =>
        entry.LatestState == null ? 0 : (int)new BitReader(entry.LatestState).ReadVarInt();

    // ---- IObjectSpawner ----

    public INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta) => meta.PrefabId == AvatarPrefab ? new Avatar() : new Mover();

    public void Despawn(NetworkId id, INetworkObjectHandler handler) { }
}
