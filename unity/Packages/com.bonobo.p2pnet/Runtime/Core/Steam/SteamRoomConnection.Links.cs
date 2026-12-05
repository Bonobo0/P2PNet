using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 게임 링크 (Steam Datagram Relay).
    ///
    /// Steam 세션은 처음 메시지를 보낼 때 맺어지므로 링크 협상 단계가 없습니다. 클라이언트는 참가가 확정되면 호스트 링크를,
    /// 호스트는 멤버를 받을 때 그 멤버의 링크를 바로 만듭니다. 세션은 항상 클라이언트의 Hello로 시작됩니다.
    /// 누가 보냈는지는 Steam이 SteamID로 보증하고, 여기서는 그 SteamID가 표의 멤버(호스트 입장)이거나
    /// 현재 호스트(클라이언트 입장)일 때만 받습니다.
    /// </summary>
    public sealed partial class SteamRoomConnection
    {
        /// <summary>받을 수 있는 메시지 크기 상한: 게임 패킷 최대 크기에 헤더 여유를 더한 값(Relay와 같음).</summary>
        private const int MaxMessageBytes = ProtocolLimits.MaxGamePacketBytes + 16;

        private const double PingRefreshSeconds = 0.5;

        private sealed class SteamLink : IPeerLink
        {
            private readonly SteamRoomConnection _owner;
            private int _rttMs;
            private long _rttCheckedAt;
            private bool _rttChecked;

            public SteamLink(SteamRoomConnection owner, PlayerRef remote, ulong remoteId)
            {
                _owner = owner;
                Remote = remote;
                RemoteId = remoteId;
            }

            public PlayerRef Remote { get; }
            public ulong RemoteId { get; }
            public LinkType Type => LinkType.Steam;
            public bool IsOpen = true;

            /// <summary>
            /// 링크가 살아 있는 동안은 항상 보낼 수 있습니다. Steam 세션이 실패해도 다음 전송에서 다시 맺기 때문입니다.
            /// 링크는 상대가 룸을 떠나거나 호스트가 바뀌면 사라집니다.
            /// </summary>
            public bool IsConnected => IsOpen && _owner._phase == Phase.Joined;

            /// <summary>Steam이 잰 왕복 지연. 네이티브 호출이라 0.5초마다 한 번만 읽습니다.</summary>
            public int RttMs
            {
                get
                {
                    long now = Now;
                    if (!_rttChecked || now - _rttCheckedAt > Ticks(PingRefreshSeconds))
                    {
                        _rttChecked = true;
                        _rttCheckedAt = now;
                        int ping = _owner._platform.GetPingMs(RemoteId);
                        if (ping >= 0) _rttMs = ping;
                    }
                    return _rttMs;
                }
            }

            public void Send(ReadOnlySpan<byte> data, Delivery delivery)
            {
                if (IsConnected) _owner._platform.SendMessage(RemoteId, _owner.Settings.Channel, data, IsReliable(delivery));
            }

            public override string ToString() => $"Steam({Remote}, {RemoteId})";
        }

        private readonly Dictionary<PlayerRef, IPeerLink> _links = new Dictionary<PlayerRef, IPeerLink>();
        private readonly LinkConditioner _conditioner;
        private readonly Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> _deliver;
        private readonly SteamMessageHandler _onMessage;
        private long _hostFailedAt = -1;

        /// <summary>네트워크 조건 시뮬레이션 설정(지연/지터/손실). 홀펀칭 관련 항목은 Steam 모드에서 쓰지 않습니다.</summary>
        public LinkSettings LinkSettings { get; }

        LinkSettings IPeerLinks.Settings => LinkSettings;

        public event Action<PlayerRef, IPeerLink> LinkChanged;
        public event Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> Received;

        IReadOnlyDictionary<PlayerRef, IPeerLink> IPeerLinks.Links => _links;

        public IPeerLink HostLink => _room != null && _links.TryGetValue(_room.Host, out var link) ? link : null;

        public bool TryGetLink(PlayerRef remote, out IPeerLink link) => _links.TryGetValue(remote, out link);

        public bool Send(PlayerRef remote, ReadOnlySpan<byte> data, Delivery delivery)
        {
            if (!_links.TryGetValue(remote, out var link) || !link.IsConnected) return false;
            link.Send(data, delivery);
            return true;
        }

        public void Broadcast(ReadOnlySpan<byte> data, Delivery delivery, PlayerRef except = default)
        {
            foreach (var pair in _links)
                if (pair.Key != except && pair.Value.IsConnected) pair.Value.Send(data, delivery);
        }

        /// <summary>시뮬레이션 손실로 버려진 패킷 수 (디버그).</summary>
        public long SimulatedDrops => _conditioner.DroppedPackets;

        /// <summary>Steam 메시지는 reliable/unreliable 두 가지입니다. reliable끼리는 순서가 지켜집니다.</summary>
        private static bool IsReliable(Delivery delivery) =>
            delivery == Delivery.ReliableOrdered || delivery == Delivery.ReliableUnordered || delivery == Delivery.ReliableSequenced;

        private void EnsureLink(PlayerRef player, ulong id)
        {
            if (_links.TryGetValue(player, out var existing) && ((SteamLink)existing).RemoteId == id) return;
            var link = new SteamLink(this, player, id);
            _links[player] = link;
            P2PLog.Info($"link {player}: {link}");
            LinkChanged?.Invoke(player, link);
        }

        private void RemoveLink(PlayerRef player, bool notify)
        {
            if (!_links.TryGetValue(player, out var link)) return;
            _links.Remove(player);
            var steam = (SteamLink)link;
            steam.IsOpen = false;
            _platform.CloseSession(steam.RemoteId);
            if (notify) LinkChanged?.Invoke(player, null);
        }

        private void DropLinks(bool notify)
        {
            if (_links.Count == 0) return;
            var players = new List<PlayerRef>(_links.Keys);
            foreach (var player in players) RemoveLink(player, notify);
        }

        /// <summary>현재 역할에 맞는 링크를 만듭니다: 호스트는 모든 멤버, 클라이언트는 호스트.</summary>
        private void ResetLinks()
        {
            if (_room == null || _state == null) return;
            ulong local = _platform.LocalId;
            if (_state.Host != local)
            {
                if (_state.TryGet(_state.Host, out var host)) EnsureLink(host.Player, host.Id);
                return;
            }
            var members = _state.Members.ToArray();
            foreach (var member in members)
            {
                if (member.Id != local) EnsureLink(member.Player, member.Id);
                if (!Active) return;
            }
        }

        private static void DiscardMessage(ulong remote, ReadOnlyMemory<byte> data, bool reliable) { }

        private void OnMessage(ulong remote, ReadOnlyMemory<byte> data, bool reliable)
        {
            if (_phase != Phase.Joined || _state == null) return;
            if (data.Length == 0 || data.Length > MaxMessageBytes) return;
            if (!_state.TryGet(remote, out var member)) return; // 표에 없는 발신자
            ulong local = _platform.LocalId;
            if (member.Id == local) return;
            if (_state.Host == local)
            {
                if (!member.Linked) MarkLinked(member);
            }
            else
            {
                if (remote != _state.Host) return; // 클라이언트는 현재 호스트가 보낸 것만 받습니다.
                _hostFailedAt = -1;
            }
            if (!_links.ContainsKey(member.Player)) return;
            var delivery = reliable ? Delivery.ReliableOrdered : Delivery.Unreliable;
            if (_conditioner.Enabled) _conditioner.Enqueue(member.Player, data, delivery);
            else Received?.Invoke(member.Player, data, delivery);
        }

        private void OnSessionRequested(ulong remote)
        {
            if (_phase != Phase.Joined || _state == null) return;
            ulong local = _platform.LocalId;
            bool accept = _state.Host == local
                ? remote != local && _state.TryGet(remote, out _) && !_bans.Contains(remote)
                : remote == _state.Host;
            if (accept) _platform.AcceptSession(remote);
            else P2PLog.Debug($"steam: ignoring a session request from {remote} (not a peer of this room)");
        }

        private void OnSessionFailed(ulong remote)
        {
            if (_phase != Phase.Joined || _state == null) return;
            if (_state.Host == _platform.LocalId || remote != _state.Host) return;
            if (_hostFailedAt < 0)
            {
                _hostFailedAt = Now;
                P2PLog.Warning("steam: the session with the host failed; retrying");
            }
            // 호스트 링크를 새 것으로 바꿔서 세션이 Hello를 다시 보내게 합니다. 그 전송이 Steam 세션을 다시 맺고,
            // 실패한 세션과 함께 사라졌을 수 있는 Hello/SessionInfo를 대신합니다.
            if (!_state.TryGet(remote, out var host) || !_links.TryGetValue(host.Player, out var old)) return;
            ((SteamLink)old).IsOpen = false;
            var link = new SteamLink(this, host.Player, host.Id);
            _links[host.Player] = link;
            LinkChanged?.Invoke(host.Player, link);
        }

        /// <summary>
        /// 클라이언트: 호스트와의 세션이 실패한 채로 너무 오래 지나면 연결을 끝냅니다. 그 전에 호스트가 돌아오거나
        /// (메시지 수신) Steam이 소유권을 넘기면(호스트 마이그레이션) 타이머는 풀립니다.
        /// </summary>
        private void CheckHostTimeout(long now)
        {
            if (_hostFailedAt < 0 || _phase != Phase.Joined) return;
            if (now - _hostFailedAt <= Ticks(Settings.HostTimeoutSeconds)) return;
            P2PLog.Warning("steam: the host did not come back and the lobby was not handed over; leaving the room");
            Close(DisconnectCode.None);
        }
    }
}
