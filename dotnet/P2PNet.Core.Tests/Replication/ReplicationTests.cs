using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Replication;

/// <summary>
/// HostReplication ↔ ClientReplication을 네트워크 없이 연결해 델타 정확성을 검증합니다.
/// 패킷 손실, ack 지연, 스폰/디스폰, 여러 파트로 나뉘는 큰 스냅샷을 섞습니다.
/// </summary>
public class ReplicationTests(ITestOutputHelper output)
{
    private sealed class Harness
    {
        public readonly HostReplication Host = new();
        public readonly ClientReplication Client = new();
        public readonly NetworkObjectRegistry HostObjects = new();
        public readonly NetworkObjectRegistry ClientObjects = new();
        public readonly ToySpawner Spawner = new();
        public readonly Random Rng;
        public readonly Queue<Tick> AckPipe = new();
        public Tick Acked;
        public int Completed, PacketsSent, PacketsLost, BytesSent;

        public Harness(int seed)
        {
            Rng = new Random(seed);
            ClientObjects.Spawner = Spawner;
        }

        public NetworkObjectEntry Spawn(int payloadBytes = 4)
        {
            var obj = new ToyObject { Value = Rng.Next(), Payload = new byte[payloadBytes] };
            Rng.NextBytes(obj.Payload);
            return HostObjects.Add(new ObjectMeta { PrefabId = (uint)Rng.Next(1, 5) }, obj);
        }

        /// <summary>한 Tick: 캡처 → 빌드 → 손실 적용 후 전달 → 완성되면 검증. ack는 ackDelay Tick 늦게 도착.</summary>
        public void Step(Tick tick, double loss, int ackDelay)
        {
            var world = Host.Capture(tick, HostObjects.NextNetworkId, HostObjects.All);
            var template = new SnapshotHeader { Tick = tick, InputMargin = SnapshotHeader.UnknownMargin, NextNetworkId = HostObjects.NextNetworkId };
            var packets = Host.Build(world, Acked, template, 1, ProtocolLimits.MaxGamePacketBytes);
            foreach (var packet in packets)
            {
                PacketsSent++;
                BytesSent += packet.Length;
                Assert.True(packet.Length <= ProtocolLimits.MaxGamePacketBytes, $"packet {packet.Length} bytes");
                if (Rng.NextDouble() < loss)
                {
                    PacketsLost++;
                    continue;
                }
                var reader = new BitReader(packet);
                var msg = MessageHeader.Read(reader);
                Assert.Equal(MessageType.Snapshot, msg.Type);
                var header = SnapshotHeader.Read(reader);
                reader.AlignToByte();
                var complete = Client.Accept(header, reader.RemainingAlignedSpan());
                if (complete == null) continue;
                Completed++;
                ClientObjects.ApplyWorld(complete, new PlayerRef(2));
                AssertSameWorld(Host.Get(complete.Tick)!, complete);
                AssertClientObjectsMatch(complete);
            }
            // ack는 ackDelay Tick 뒤에 호스트에 도착 (중간 손실도 흉내)
            AckPipe.Enqueue(Client.Latest?.Tick ?? Tick.None);
            while (AckPipe.Count > ackDelay)
            {
                var ack = AckPipe.Dequeue();
                if (Rng.NextDouble() >= loss && ack > Acked) Acked = ack;
            }
        }

        private static void AssertSameWorld(WorldState expected, WorldState actual)
        {
            Assert.Equal(expected.Tick, actual.Tick);
            Assert.Equal(expected.Objects.Keys.OrderBy(k => k.Raw), actual.Objects.Keys.OrderBy(k => k.Raw));
            foreach (var pair in expected.Objects)
            {
                var got = actual.Objects[pair.Key];
                Assert.Equal(pair.Value.Meta, got.Meta);
                Assert.Equal(pair.Value.State, got.State);
            }
        }

        private void AssertClientObjectsMatch(WorldState world)
        {
            Assert.Equal(world.Objects.Count, ClientObjects.Count);
            Assert.Equal(world.Objects.Count, Spawner.Objects.Count);
            foreach (var pair in world.Objects)
            {
                var toy = Spawner.Objects[pair.Key];
                var writer = new BitWriter();
                toy.WriteState(writer);
                Assert.Equal(pair.Value.State, writer.ToArray());
            }
        }
    }

    [Theory]
    [InlineData(0.0, 1)]
    [InlineData(0.1, 3)]
    [InlineData(0.3, 5)]
    public void DeltaStream_WithLossAndChurn_AlwaysReconstructsHostState(double loss, int ackDelay)
    {
        var h = new Harness(seed: 42);
        var live = new List<NetworkObjectEntry>();
        for (int i = 0; i < 20; i++) live.Add(h.Spawn());

        for (int t = 1; t <= 600; t++)
        {
            // 일부 오브젝트만 변경 (델타가 의미 있게)
            foreach (var entry in live)
                if (h.Rng.NextDouble() < 0.3)
                {
                    var toy = (ToyObject)entry.Handler;
                    toy.Value++;
                    toy.Position = new NetVector3(toy.Position.X + 0.1f, 0, t % 100);
                }
            if (h.Rng.NextDouble() < 0.05) live.Add(h.Spawn());
            if (live.Count > 5 && h.Rng.NextDouble() < 0.05)
            {
                var victim = live[h.Rng.Next(live.Count)];
                live.Remove(victim);
                h.HostObjects.Remove(victim.Id);
            }
            if (h.Rng.NextDouble() < 0.02 && live.Count > 0)
            {
                var entry = live[h.Rng.Next(live.Count)];
                var meta = entry.Meta;
                meta.InputAuthority = new PlayerRef(h.Rng.Next(1, 4));
                h.HostObjects.SetMeta(entry, meta);
            }
            h.Step(new Tick(t), loss, ackDelay);
        }

        output.WriteLine($"loss {loss:P0} ackDelay {ackDelay}: completed {h.Completed}/600, packets {h.PacketsSent} (lost {h.PacketsLost}), " +
                         $"avg {h.BytesSent / 600.0:0} bytes/tick, full {h.Host.FullSnapshots} delta {h.Host.DeltaSnapshots}, missing baseline {h.Client.MissingBaseline}");
        Assert.True(h.Completed > 600 * (1 - loss) * 0.8);
        Assert.True(h.Host.DeltaSnapshots > h.Host.FullSnapshots);
        Assert.Equal(0, h.Client.MissingBaseline);
    }

    [Fact]
    public void LargeWorld_IsSplitIntoParts_AndOnlyCompleteTicksApply()
    {
        var h = new Harness(seed: 5);
        for (int i = 0; i < 120; i++) h.Spawn(payloadBytes: 40); // ~5KB 전체 상태 → 여러 파트
        var world = h.Host.Capture(new Tick(1), h.HostObjects.NextNetworkId, h.HostObjects.All);
        var template = new SnapshotHeader { Tick = new Tick(1), InputMargin = SnapshotHeader.UnknownMargin };
        var packets = h.Host.Build(world, Tick.None, template, 1, ProtocolLimits.MaxGamePacketBytes);
        Assert.InRange(packets.Count, 5, 10);

        // 마지막 파트를 빼고 전달하면 완성되지 않음
        WorldState? complete = null;
        foreach (var packet in packets.Take(packets.Count - 1).Reverse())
        {
            var reader = new BitReader(packet);
            MessageHeader.Read(reader);
            var header = SnapshotHeader.Read(reader);
            reader.AlignToByte();
            complete = h.Client.Accept(header, reader.RemainingAlignedSpan());
            Assert.Null(complete);
        }
        var last = new BitReader(packets[^1]);
        MessageHeader.Read(last);
        var lastHeader = SnapshotHeader.Read(last);
        last.AlignToByte();
        complete = h.Client.Accept(lastHeader, last.RemainingAlignedSpan());
        Assert.NotNull(complete);
        Assert.Equal(120, complete!.Objects.Count);
    }

    [Fact]
    public void UnchangedWorld_SendsTinyDeltas()
    {
        var h = new Harness(seed: 9);
        for (int i = 0; i < 50; i++) h.Spawn(payloadBytes: 16);
        h.Step(new Tick(1), 0, 0);
        int fullBytes = h.BytesSent;
        h.Step(new Tick(2), 0, 0);
        int deltaBytes = h.BytesSent - fullBytes;
        output.WriteLine($"full {fullBytes} bytes, unchanged delta {deltaBytes} bytes");
        Assert.True(deltaBytes < 40, $"unchanged delta was {deltaBytes} bytes");
    }

    [Fact]
    public void LateJoin_AndStaleAck_GetFullState()
    {
        var h = new Harness(seed: 1);
        for (int i = 0; i < 10; i++) h.Spawn();
        for (int t = 1; t <= 100; t++)
        {
            var world = h.Host.Capture(new Tick(t), h.HostObjects.NextNetworkId, h.HostObjects.All);
            if (t < 100) continue;
            // 64 Tick보다 오래된 ack → 베이스라인 없음 → 전체 상태
            var packets = h.Host.Build(world, new Tick(10), new SnapshotHeader { Tick = new Tick(t), InputMargin = SnapshotHeader.UnknownMargin }, 1, 1000);
            var reader = new BitReader(packets[0]);
            MessageHeader.Read(reader);
            var header = SnapshotHeader.Read(reader);
            Assert.Equal(Tick.None, header.Baseline);
        }
    }

    [Fact]
    public void ObjectHistory_InterpolatesBetweenSamples()
    {
        var entry = new NetworkObjectRegistry();
        var world1 = new WorldState { Tick = new Tick(10) };
        world1.Objects[new NetworkId(1)] = new ObjectRecord { Meta = new ObjectMeta { PrefabId = 1 }, State = [1] };
        entry.ApplyWorld(world1, PlayerRef.None);
        var world2 = new WorldState { Tick = new Tick(12) };
        world2.Objects[new NetworkId(1)] = new ObjectRecord { Meta = new ObjectMeta { PrefabId = 1 }, State = [2] };
        entry.ApplyWorld(world2, PlayerRef.None);

        Assert.True(entry.TryGet(new NetworkId(1), out var obj));
        Assert.True(obj.TryGetInterpolation(11.0, out var from, out var to, out float alpha));
        Assert.Equal(new Tick(10), from.Tick);
        Assert.Equal(new Tick(12), to.Tick);
        Assert.Equal(0.5f, alpha, 3);
        Assert.True(obj.TryGetInterpolation(20.0, out from, out to, out _));
        Assert.Equal(new Tick(12), from.Tick);
        Assert.Equal(from.Tick, to.Tick);
    }
}
