namespace P2PNet.Core.Tests.Prediction;

public struct MoveInput : INetworkInput
{
    public sbyte Dx;
    public bool Jump;

    public void Write(BitWriter writer)
    {
        writer.WriteByte((byte)Dx);
        writer.WriteBool(Jump);
    }

    public void Read(BitReader reader)
    {
        Dx = (sbyte)reader.ReadByte();
        Jump = reader.ReadBool();
    }
}

/// <summary>결정적 토이 캐릭터: 정수 좌표라서 호스트와 클라이언트 시뮬레이션 결과가 비트 단위로 같습니다.</summary>
public sealed class Avatar : INetworkObjectHandler
{
    public int X;
    public int Jumps;

    public void WriteState(BitWriter writer)
    {
        writer.WriteVarInt(X);
        writer.WriteVarInt(Jumps);
    }

    public void ReadState(BitReader reader, Tick tick)
    {
        X = (int)reader.ReadVarInt();
        Jumps = (int)reader.ReadVarInt();
    }
}

/// <summary>입력 없이 매 Tick +1씩 움직이는 공 (클라이언트 권한 이양 테스트용).</summary>
public sealed class Ball : INetworkObjectHandler
{
    public int X;

    public void WriteState(BitWriter writer) => writer.WriteVarInt(X);
    public void ReadState(BitReader reader, Tick tick) => X = (int)reader.ReadVarInt();
}

/// <summary>
/// 토이 게임 규칙. 호스트는 자기가 State Authority인 오브젝트를, 클라이언트는 Predicted/자기 권한 오브젝트를 시뮬레이션합니다.
/// </summary>
public sealed class ToyGame : ISimulation, IObjectSpawner
{
    public const uint AvatarPrefab = 1;
    public const uint BallPrefab = 2;

    private readonly NetworkSession _session;

    public ToyGame(NetworkSession session)
    {
        _session = session;
        session.Simulation = this;
        session.Objects.Spawner = this;
        // 로컬 플레이어가 조작하는 오브젝트는 예측합니다.
        session.Objects.Spawned += entry => entry.Predicted = !session.IsHost && session.HasInputAuthority(entry);
    }

    /// <summary>로컬 입력 스크립트 (Tick → 입력).</summary>
    public Func<Tick, MoveInput> Script { get; set; } = _ => default;

    public int ForwardJumpEvents;
    public int ResimulatedJumps;
    public readonly List<Tick> ForwardJumpTicks = [];
    public int ResimulatedCalls;
    public readonly List<(Tick Tick, int X)> ForwardAvatarX = [];

    public void WriteInput(Tick tick, BitWriter writer) => Script(tick).Write(writer);

    public void Simulate(Tick tick)
    {
        if (_session.IsResimulation) ResimulatedCalls++;
        foreach (var entry in _session.Objects.All)
        {
            bool simulate = _session.HasStateAuthority(entry) || entry.Predicted;
            if (!simulate) continue;
            switch (entry.Handler)
            {
                case Avatar avatar when _session.TryGetInput<MoveInput>(entry, out var input):
                    avatar.X += input.Dx * 10;
                    if (input.Jump)
                    {
                        avatar.Jumps++;
                        if (_session.IsForward) // 1회성 이벤트는 순방향에서만
                        {
                            ForwardJumpEvents++;
                            ForwardJumpTicks.Add(tick);
                        }
                        else
                        {
                            ResimulatedJumps++;
                        }
                    }
                    if (_session.IsForward && entry.Predicted) ForwardAvatarX.Add((tick, avatar.X));
                    break;
                case Ball ball:
                    ball.X += 1;
                    break;
            }
        }
    }

    public INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta) => meta.PrefabId == BallPrefab ? new Ball() : new Avatar();

    public void Despawn(NetworkId id, INetworkObjectHandler handler) { }
}
