namespace P2PNet.Core.Tests.Replication;

/// <summary>테스트용 오브젝트: 정수 값 + 위치 + 가변 길이 payload.</summary>
public sealed class ToyObject : INetworkObjectHandler
{
    public int Value;
    public NetVector3 Position;
    public byte[] Payload = [];
    public Tick LastAppliedTick;
    public int ReadCount;

    public void WriteState(BitWriter writer)
    {
        writer.WriteVarInt(Value);
        writer.WriteQuantizedVector3(Position, -512f, 512f, 0.01f);
        writer.WriteBytesWithLength(Payload, 800);
    }

    public void ReadState(BitReader reader, Tick tick)
    {
        Value = (int)reader.ReadVarInt();
        Position = reader.ReadQuantizedVector3(-512f, 512f, 0.01f);
        Payload = reader.ReadBytesWithLength(800);
        LastAppliedTick = tick;
        ReadCount++;
    }
}

/// <summary>클라이언트 쪽 스포너: 만들어진 ToyObject를 ID별로 보관합니다.</summary>
public sealed class ToySpawner : IObjectSpawner
{
    public readonly Dictionary<NetworkId, ToyObject> Objects = [];
    public readonly List<NetworkId> Spawned = [];
    public readonly List<NetworkId> Despawned = [];

    public INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta)
    {
        var obj = new ToyObject();
        Objects[id] = obj;
        Spawned.Add(id);
        return obj;
    }

    public void Despawn(NetworkId id, INetworkObjectHandler handler)
    {
        Objects.Remove(id);
        Despawned.Add(id);
    }
}
