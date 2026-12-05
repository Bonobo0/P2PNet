using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// RPC 라우팅. 모든 RPC는 호스트를 거칩니다.
    ///
    /// - 호출: 로컬 역할이 Sources에 있어야 합니다. 클라이언트는 호스트에게 보내고, 호스트는 대상 클라이언트에게 직접 보냅니다.
    ///   호출한 피어가 대상이고 InvokeLocal이면 네트워크를 거치지 않고 바로 실행합니다(반환값 true).
    /// - 호스트 수신: 자기 쪽 선언 정보(<see cref="IRpcHandler.TryGetRpcMeta"/>)로 발신자 권한을 확인하고, 대상을 계산해서
    ///   발신자를 뺀 클라이언트에게 전달하고, 호스트가 대상이면 실행합니다.
    /// - 클라이언트 수신: 호스트가 보낸 RPC만 실행합니다. 대상 오브젝트가 아직 스폰되지 않았으면(스냅샷보다 RPC가 먼저 도착)
    ///   잠시 보관했다가 스냅샷 적용 뒤에 실행합니다.
    /// - 재시뮬레이션 중의 호출은 무시합니다(순방향 Tick에서 이미 보냈음).
    /// </summary>
    public sealed partial class NetworkSession
    {
        private const double PendingRpcSeconds = 2.0;
        private const int MaxPendingRpcs = 128;

        private readonly List<PendingRpc> _pendingRpcs = new List<PendingRpc>();

        private struct PendingRpc
        {
            public RpcHeader Header;
            public byte[] Args;
            public double ReceivedAt;
        }

        /// <summary>RPC 선언 조회와 실행. 없으면 RPC를 받지 않습니다.</summary>
        public IRpcHandler RpcHandler { get; set; }

        public RpcStats Rpcs { get; } = new RpcStats();

        /// <summary>
        /// RPC를 호출합니다. 로컬에서 바로 실행해야 하면 true를 돌려주고, 그때 쓸 info를 채웁니다.
        /// 권한이 없거나 세션이 돌고 있지 않으면 보내지 않고 false를 돌려줍니다.
        /// </summary>
        public bool SendRpc(NetworkObjectEntry entry, int behaviour, uint rpcId, RpcMeta meta, ReadOnlySpan<byte> args, out RpcInfo info)
        {
            info = new RpcInfo(LocalPlayer, Tick, isInvokeLocal: true);
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if ((uint)behaviour > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(behaviour));
            if (!IsRunning || IsResimulation) return false;
            if (!Objects.TryGet(entry.Id, out var current) || !ReferenceEquals(current, entry)) return false;
            if (args.Length > RpcHeader.MaxArgsBytes)
            {
                P2PLog.Error($"rpc {rpcId:X8} on {entry.Id}: arguments are {args.Length} bytes (max {RpcHeader.MaxArgsBytes})");
                return false;
            }

            byte localRole = RoleOf(entry, LocalPlayer);
            if (((byte)meta.Sources & localRole) == 0)
            {
                Rpcs.Denied++;
                P2PLog.Warning($"rpc {rpcId:X8} on {entry.Id}: {LocalPlayer} is not allowed to call it (sources {meta.Sources})");
                return false;
            }

            var header = new RpcHeader { Object = entry.Id, Behaviour = (byte)behaviour, RpcId = rpcId, Source = PlayerRef.None, Tick = Tick };
            if (IsHost)
            {
                header.Source = LocalPlayer;
                Forward(entry, header, meta, args, exclude: LocalPlayer);
            }
            else
            {
                var room = Connection.Room;
                if (room != null && SendRpcPacket(room.Host, header, args, meta.Delivery)) Rpcs.Sent++;
            }
            return meta.InvokeLocal && ((byte)meta.Targets & localRole) != 0;
        }

        /// <summary>플레이어의 오브젝트 기준 역할 (RpcSources/RpcTargets 비트).</summary>
        private byte RoleOf(NetworkObjectEntry entry, PlayerRef player)
        {
            if (!player.IsValid) return 0;
            var meta = entry.Meta;
            var stateAuthority = meta.IsHostAuthority ? (Connection.Room?.Host ?? PlayerRef.None) : meta.StateAuthority;
            byte role = 0;
            if (player == stateAuthority) role |= (byte)RpcTargets.StateAuthority;
            if (player == meta.InputAuthority) role |= (byte)RpcTargets.InputAuthority;
            return role == 0 ? (byte)RpcTargets.Proxies : role;
        }

        /// <summary>호스트: 대상 클라이언트(발신자 제외)에게 보냅니다.</summary>
        private void Forward(NetworkObjectEntry entry, RpcHeader header, RpcMeta meta, ReadOnlySpan<byte> args, PlayerRef exclude)
        {
            foreach (var client in _clients.Keys)
            {
                if (client == exclude || ((byte)meta.Targets & RoleOf(entry, client)) == 0) continue;
                if (!SendRpcPacket(client, header, args, meta.Delivery)) continue;
                if (header.Source == LocalPlayer) Rpcs.Sent++;
                else Rpcs.Forwarded++;
            }
        }

        private bool SendRpcPacket(PlayerRef target, RpcHeader header, ReadOnlySpan<byte> args, Delivery delivery)
        {
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.Rpc, Connection.Control.Epoch).Write(writer);
                header.Write(writer);
                writer.AlignToByte();
                writer.WriteBytes(args);
                bool sent = Connection.Links.Send(target, writer.AsSpan(), delivery);
                if (sent) Stats.BytesSent += writer.ByteLength;
                return sent;
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        private void HandleRpc(PlayerRef from, RpcHeader header, BitReader reader)
        {
            if (State != SessionState.Running) return;
            reader.AlignToByte();
            var args = reader.RemainingAlignedSpan();
            if (args.Length > RpcHeader.MaxArgsBytes) throw new ProtocolException("RPC arguments too large");
            Rpcs.Received++;

            if (IsHost)
            {
                if (!_clients.ContainsKey(from)) return;
                if (!Objects.TryGet(header.Object, out var entry) || RpcHandler == null ||
                    !RpcHandler.TryGetRpcMeta(entry, header.Behaviour, header.RpcId, out var meta))
                {
                    Rpcs.Dropped++;
                    return;
                }
                if (((byte)meta.Sources & RoleOf(entry, from)) == 0)
                {
                    Rpcs.Denied++;
                    P2PLog.Debug($"rpc {header.RpcId:X8} on {entry.Id} from {from} denied (sources {meta.Sources})");
                    return;
                }
                header.Source = from; // 클라이언트가 보낸 값은 믿지 않습니다.
                Forward(entry, header, meta, args, exclude: from);
                if (((byte)meta.Targets & RoleOf(entry, LocalPlayer)) != 0) InvokeRpcHandler(entry, header, args);
                return;
            }

            // 클라이언트: 호스트가 보낸 것만 받습니다.
            var room = Connection.Room;
            if (room == null || from != room.Host)
            {
                Rpcs.Dropped++;
                return;
            }
            if (Objects.TryGet(header.Object, out var target))
            {
                InvokeRpcHandler(target, header, args);
                return;
            }
            if (_pendingRpcs.Count >= MaxPendingRpcs) _pendingRpcs.RemoveAt(0);
            _pendingRpcs.Add(new PendingRpc { Header = header, Args = args.ToArray(), ReceivedAt = _time.Now });
            Rpcs.Buffered++;
        }

        private void InvokeRpcHandler(NetworkObjectEntry entry, RpcHeader header, ReadOnlySpan<byte> args)
        {
            var handler = RpcHandler;
            if (handler == null)
            {
                Rpcs.Dropped++;
                return;
            }
            Rpcs.Invoked++;
            // 핸들러는 게임 코드입니다. 예외가 네트워크 이벤트 처리(PollEvents)를 끊지 않게 여기서 막습니다.
            byte[] buffer = args.ToArray();
            try
            {
                handler.InvokeRpc(entry, header.Behaviour, header.RpcId, new BitReader(buffer), new RpcInfo(header.Source, header.Tick, isInvokeLocal: false));
            }
            catch (Exception ex)
            {
                P2PLog.Error($"rpc {header.RpcId:X8} on {entry.Id} threw: {ex}");
            }
        }

        /// <summary>클라이언트: 스냅샷으로 오브젝트가 생긴 뒤 보관한 RPC를 실행합니다. 오래된 것은 버립니다.</summary>
        private void DeliverPendingRpcs()
        {
            if (_pendingRpcs.Count == 0) return;
            double now = _time.Now;
            for (int i = 0; i < _pendingRpcs.Count;)
            {
                var pending = _pendingRpcs[i];
                if (Objects.TryGet(pending.Header.Object, out var entry))
                {
                    _pendingRpcs.RemoveAt(i);
                    InvokeRpcHandler(entry, pending.Header, pending.Args);
                    continue;
                }
                if (now - pending.ReceivedAt > PendingRpcSeconds)
                {
                    _pendingRpcs.RemoveAt(i);
                    Rpcs.Dropped++;
                    continue;
                }
                i++;
            }
        }
    }
}
