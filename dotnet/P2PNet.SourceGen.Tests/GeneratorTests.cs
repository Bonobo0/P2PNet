using System.Reflection;
using Xunit.Abstractions;

namespace P2PNet.SourceGen.Tests;

public class GeneratorTests(ITestOutputHelper output)
{
    private const string GameSource = """
        using P2PNet;
        using UnityEngine;

        namespace Game
        {
            public enum Mood : byte { Calm = 0, Angry = 200 }
            public enum Offset : short { Back = -5, Forward = 5 }

            public struct Stats : INetworkStruct
            {
                public int Hp;
                public float Speed;
                public void Write(BitWriter writer) { writer.WriteVarInt(Hp); writer.WriteFloat(Speed); }
                public void Read(BitReader reader) { Hp = (int)reader.ReadVarInt(); Speed = reader.ReadFloat(); }
            }

            public partial class Player : NetworkBehaviour
            {
                [Networked] private int _score;
                [Networked] int m_lives;
                [Networked] public string title;
                [Networked(MaxLength = 16)] private string _nick;
                [Networked(Min = -100, Max = 100, Precision = 0.01f)] private float _speed;
                [Networked(Min = -50, Max = 50, Precision = 0.01f)] private Vector3 _position;
                [Networked] private Quaternion _rotation;
                [Networked] private bool _alive;
                [Networked] private Mood _mood;
                [Networked] private Offset _offset;
                [Networked] private Tick _spawnTick;
                [Networked] private NetworkId _target;
                [Networked] private PlayerRef _owner;
                [Networked] private Stats _stats;
                [Networked] private Color _color;
                [Networked] private Vector2Int _cell;
                [Networked] private ulong _big;
                [Networked] private sbyte _tiny;
                [Networked] private double _precise;
                [Networked] private NetVector3 _raw;
                [field: Networked] public int Level { get; set; }
                [Networked] private int @event;

                public int Jumps;
                public string LastMessage;
                public RpcInfo LastInfo;
                public int Moves;

                [Rpc]
                void Jump(int power, string message, RpcInfo info)
                {
                    Jumps += power;
                    LastMessage = message;
                    LastInfo = info;
                }

                [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority, Channel = RpcChannel.Unreliable, InvokeLocal = false)]
                protected void Move(Vector3 direction, Mood mood)
                {
                    Moves++;
                    _position = direction;
                    _mood = mood;
                }
            }

            public partial class Champion : Player
            {
                [Networked] private int _crowns;
                public int Waves;

                [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
                void Wave() => Waves++;
            }

            public partial class Outer
            {
                public partial class Inner : NetworkBehaviour
                {
                    [Networked] int _x;
                    public int Pings;
                    [Rpc] void Ping() => Pings++;
                }
            }

            public partial class Box<T> : NetworkBehaviour
            {
                [Networked] private int _size;
            }
        }
        """;

    private static readonly Lazy<(GeneratorHarness.Result Result, Assembly Assembly)> Game = new(() =>
    {
        var result = GeneratorHarness.Run(GameSource);
        return (result, result.Load());
    });

    [Fact]
    public void Game_GeneratesCompilableCode_WithoutDiagnostics()
    {
        var result = Game.Value.Result;
        output.WriteLine(result.GeneratedText);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.Errors);
        Assert.Equal(4, result.GeneratedTrees.Length); // Player, Champion, Outer.Inner, Box<T>
    }

    [Fact]
    public void NetworkedFields_RoundTrip_ThroughGeneratedProperties()
    {
        var assembly = Game.Value.Assembly;
        var source = assembly.New("Game.Player");
        source.Set("Score", 1234);
        source.Set("Lives", -3);
        source.Set("Title", "Champion");
        source.Set("Nick", "nick");
        source.Set("Speed", 12.345f);
        source.Set("Position", assembly.Unity("Vector3", 1.5f, -2.25f, 40f));
        source.Set("Rotation", assembly.Unity("Quaternion", 0f, 0.7071068f, 0f, 0.7071068f));
        source.Set("Alive", true);
        source.Set("Mood", Enum.ToObject(assembly.GetType("Game.Mood")!, 200));
        source.Set("Offset", Enum.ToObject(assembly.GetType("Game.Offset")!, -5));
        source.Set("SpawnTick", new Tick(777));
        source.Set("Target", new NetworkId(42));
        source.Set("Owner", new PlayerRef(3));
        var stats = Activator.CreateInstance(assembly.GetType("Game.Stats")!)!;
        stats.Set("Hp", 90);
        stats.Set("Speed", 2.5f);
        source.Set("Stats", stats);
        source.Set("Color", assembly.Unity("Color", 0.1f, 0.2f, 0.3f, 1f));
        source.Set("Cell", assembly.Unity("Vector2Int", -7, 9));
        source.Set("Big", ulong.MaxValue);
        source.Set("Tiny", (sbyte)-100);
        source.Set("Precise", Math.PI);
        source.Set("Raw", new NetVector3(1, 2, 3));
        source.Set("Level", 17);
        source.Set("Event", 5);

        var bytes = (byte[])source.Call("TestSerialize")!;
        var target = assembly.New("Game.Player");
        target.Call("TestDeserialize", bytes);

        foreach (var name in new[] { "Score", "Lives", "Title", "Nick", "Alive", "Mood", "Offset", "SpawnTick", "Target", "Owner", "Color", "Cell", "Big", "Tiny", "Precise", "Raw", "Level", "Event" })
            Assert.Equal(source.Get(name), target.Get(name));
        Assert.Equal(12.345f, (float)target.Get("Speed")!, 0.01f);
        var position = target.Get("Position")!;
        Assert.Equal(-2.25f, (float)position.Get("y")!, 0.01f);
        Assert.Equal(0.7071068f, (float)target.Get("Rotation")!.Get("y")!, 0.01f);
        Assert.Equal(90, target.Get("Stats")!.Get("Hp"));

        // 같은 상태는 같은 바이트 (예측 비교의 전제)
        Assert.Equal(bytes, (byte[])target.Call("TestSerialize")!);
        output.WriteLine($"Player state: {bytes.Length} bytes");
    }

    [Fact]
    public void DerivedBehaviour_SerializesBaseFieldsFirst_AndSeesBaseRpcs()
    {
        var assembly = Game.Value.Assembly;
        var champion = assembly.New("Game.Champion");
        champion.Set("Score", 5);
        champion.Set("Crowns", 3);
        var copy = assembly.New("Game.Champion");
        copy.Call("TestDeserialize", (byte[])champion.Call("TestSerialize")!);
        Assert.Equal(5, copy.Get("Score"));
        Assert.Equal(3, copy.Get("Crowns"));

        uint jump = RpcIds.Compute("Game.Player", "Jump");
        uint wave = RpcIds.Compute("Game.Champion", "Wave");
        var args = new object?[] { jump, null };
        Assert.True((bool)champion.Call("TestMeta", args)!);
        args = new object?[] { wave, null };
        Assert.True((bool)champion.Call("TestMeta", args)!);
        var meta = (RpcMeta)args[1]!;
        Assert.Equal(RpcSources.StateAuthority, meta.Sources);
        Assert.Equal(RpcTargets.All, meta.Targets);

        Assert.True((bool)champion.Call("TestInvoke", wave, Array.Empty<byte>(), default(RpcInfo))!);
        Assert.Equal(1, champion.Get("Waves"));
    }

    [Fact]
    public void Rpc_SendsArguments_RunsLocally_AndDispatchesRemoteCalls()
    {
        var assembly = Game.Value.Assembly;
        var player = assembly.New("Game.Player");
        player.Call("RpcJump", 3, "hi");

        var sent = ((System.Collections.IList)player.Get("Sent")!)[0]!;
        uint rpcId = (uint)sent.Get("Item1")!;
        var meta = (RpcMeta)sent.Get("Item2")!;
        var args = (byte[])sent.Get("Item3")!;
        Assert.Equal(RpcIds.Compute("Game.Player", "Jump"), rpcId); // 생성기와 Core가 같은 ID 규칙
        Assert.Equal(RpcSources.All, meta.Sources);
        Assert.Equal(RpcChannel.Reliable, meta.Channel);
        Assert.True(meta.InvokeLocal);
        Assert.Equal(3, player.Get("Jumps")); // 로컬 실행
        Assert.True(((RpcInfo)player.Get("LastInfo")!).IsInvokeLocal);

        var remote = assembly.New("Game.Player");
        var info = new RpcInfo(new PlayerRef(7), new Tick(99), false);
        Assert.True((bool)remote.Call("TestInvoke", rpcId, args, info)!);
        Assert.Equal(3, remote.Get("Jumps"));
        Assert.Equal("hi", remote.Get("LastMessage"));
        Assert.Equal(new PlayerRef(7), ((RpcInfo)remote.Get("LastInfo")!).Source);

        // InvokeLocal = false: 보내기만 하고 로컬 실행은 없음
        player.Call("RpcMove", assembly.Unity("Vector3", 1f, 0f, 0f), Enum.ToObject(assembly.GetType("Game.Mood")!, 200));
        var move = ((System.Collections.IList)player.Get("Sent")!)[1]!;
        var moveMeta = (RpcMeta)move.Get("Item2")!;
        Assert.Equal(RpcSources.InputAuthority, moveMeta.Sources);
        Assert.Equal(RpcTargets.StateAuthority, moveMeta.Targets);
        Assert.Equal(RpcChannel.Unreliable, moveMeta.Channel);
        Assert.False(moveMeta.InvokeLocal);
        Assert.Equal(0, player.Get("Moves"));
        Assert.True((bool)remote.Call("TestInvoke", (uint)move.Get("Item1")!, (byte[])move.Get("Item3")!, info)!);
        Assert.Equal(1, remote.Get("Moves"));
        Assert.Equal(200, Convert.ToInt32(remote.Get("Mood")));

        // 모르는 RPC
        Assert.False((bool)remote.Call("TestInvoke", 0x12345678u, Array.Empty<byte>(), info)!);
    }

    [Fact]
    public void NestedAndGenericTypes_AreSupported()
    {
        var assembly = Game.Value.Assembly;
        var inner = assembly.New("Game.Outer+Inner");
        inner.Set("X", 11);
        inner.Call("RpcPing");
        Assert.Equal(1, inner.Get("Pings"));
        Assert.Equal(RpcIds.Compute("Game.Outer.Inner", "Ping"), (uint)((System.Collections.IList)inner.Get("Sent")!)[0]!.Get("Item1")!);

        var box = Activator.CreateInstance(assembly.GetType("Game.Box`1")!.MakeGenericType(typeof(int)))!;
        box.Set("Size", 4);
        var copy = Activator.CreateInstance(box.GetType())!;
        copy.Call("TestDeserialize", (byte[])box.Call("TestSerialize")!);
        Assert.Equal(4, copy.Get("Size"));
    }

    [Fact]
    public void PropertyNames_FollowFieldNamingRules()
    {
        Assert.Equal("Score", NetworkBehaviourGenerator.PropertyNameFor("_score"));
        Assert.Equal("Score", NetworkBehaviourGenerator.PropertyNameFor("m_score"));
        Assert.Equal("Score", NetworkBehaviourGenerator.PropertyNameFor("score"));
        Assert.Null(NetworkBehaviourGenerator.PropertyNameFor("Score"));
        Assert.Null(NetworkBehaviourGenerator.PropertyNameFor("_1st"));
    }
}
