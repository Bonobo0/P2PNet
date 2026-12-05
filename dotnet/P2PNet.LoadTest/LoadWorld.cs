namespace P2PNet.LoadTest;

/// <summary>
/// Game traffic stand-in for one peer. The host keeps <see cref="LoadOptions.ObjectsPerPlayer"/> objects per player
/// whose state changes every tick (so every delta snapshot carries all of them, like moving characters); clients
/// send fixed-size input every tick and only interpolate (no prediction, so the generator spends little CPU).
/// </summary>
public sealed class LoadWorld : IObjectSpawner, ISimulation
{
    private const uint Prefab = 1;

    private sealed class Mover(int size) : INetworkObjectHandler
    {
        public uint Counter;
        private readonly byte[] _bytes = new byte[size];

        public void WriteState(BitWriter writer)
        {
            // Changes every tick; the rest stays fixed so the size is exact.
            BitConverter.TryWriteBytes(_bytes, Counter);
            writer.WriteBytes(_bytes);
        }

        public void ReadState(BitReader reader, Tick tick) => reader.SkipBytes(_bytes.Length);
    }

    private readonly NetworkSession _session;
    private readonly LoadOptions _options;
    private readonly List<Mover> _hosted = [];
    private readonly byte[] _input;

    public LoadWorld(NetworkSession session, LoadOptions options)
    {
        _session = session;
        _options = options;
        _input = new byte[options.InputBytes];
        session.Objects.Spawner = this;
        session.Simulation = this;
        session.Started += () => { if (session.IsHost) SpawnFor(session.LocalPlayer); };
        session.ClientJoined += SpawnFor;
        session.Objects.Spawned += e => e.Predicted = false;
    }

    private void SpawnFor(PlayerRef player)
    {
        for (int i = 0; i < _options.ObjectsPerPlayer; i++)
        {
            var mover = new Mover(_options.StateBytes);
            _hosted.Add(mover);
            _session.Spawn(Prefab, mover, inputAuthority: player, flags: ObjectFlags.DestroyWhenInputAuthorityLeaves);
        }
    }

    public void WriteInput(Tick tick, BitWriter writer)
    {
        BitConverter.TryWriteBytes(_input, tick.Raw);
        writer.WriteBytes(_input);
    }

    public void Simulate(Tick tick)
    {
        if (!_session.IsHost) return;
        foreach (var mover in _hosted) mover.Counter++;
    }

    public INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta) => new Mover(_options.StateBytes);

    public void Despawn(NetworkId id, INetworkObjectHandler handler) => _hosted.Remove((Mover)handler);
}
