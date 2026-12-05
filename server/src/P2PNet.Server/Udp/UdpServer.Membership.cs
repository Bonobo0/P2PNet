using LiteNetLib;
using P2PNet.Server.Rooms;

namespace P2PNet.Server.Udp;

/// <summary>룸 멤버십: 티켓 검증, 참가/이탈, 호스트 권한 제어 메시지, 호스트 교체.</summary>
public sealed partial class UdpServer
{
    private enum ClaimResult { Accepted, Rejected }

    private void HandleConnectionRequest(ConnectionRequest request)
    {
        var raw = request.Data;
        if (!ConnectData.TryRead(raw.RawData, raw.Position, raw.AvailableBytes, out var data))
        {
            Reject(request, DisconnectCode.InvalidRequest);
            return;
        }
        if (data.ProtocolVersion != ProtocolInfo.Version)
        {
            Reject(request, DisconnectCode.ProtocolMismatch);
            return;
        }
        if (data.Kind != ConnectKind.Control)
        {
            Reject(request, DisconnectCode.InvalidRequest);
            return;
        }

        DisconnectCode rejectCode = DisconnectCode.InvalidTicket;
        bool redeemed = _rooms.TryRedeemTicket(data.Token, (room, ticket) =>
        {
            if (room.BannedAccounts.Contains(ticket.AccountId))
            {
                rejectCode = DisconnectCode.Kicked;
                return ClaimResult.Rejected;
            }

            // 같은 계정의 이전 연결은 이탈로 처리한 뒤 새 멤버로 받습니다(PlayerRef는 새로 발급).
            // 이전 연결이 혼자 있던 호스트여도 룸은 지우지 않습니다. 새 연결이 곧 들어와 호스트가 됩니다.
            var previous = room.FindMemberByAccount(ticket.AccountId);
            if (previous is not null)
            {
                _logger.LogInformation("Room {RoomId}: {Player} replaced by a new connection of the same account", room.Id, previous.Player);
                DetachAndDisconnect(previous, DisconnectCode.Replaced);
                RemoveMemberLocked(room, previous, LeaveReason.Disconnected, keepEmptyRoom: true);
                if (room.Removed)
                {
                    rejectCode = DisconnectCode.RoomClosed;
                    return ClaimResult.Rejected;
                }
            }

            if (room.Members.Count >= room.MaxPlayers)
            {
                rejectCode = DisconnectCode.RoomFull;
                return ClaimResult.Rejected;
            }

            var member = new RoomMember
            {
                Player = new PlayerRef(room.NextPlayerId++),
                AccountId = ticket.AccountId,
                DisplayName = ticket.DisplayName,
                JoinOrder = room.NextJoinOrder++,
            };
            if (room.Members.Count == 0)
            {
                room.Host = member.Player;
                if (room.Epoch == 0) room.Epoch = 1;
            }

            var peer = request.Accept();
            peer.Tag = new ControlSession(peer, room, member.Player, _options);
            member.Peer = peer;
            room.Members.Add(member);
            room.Claimed = true;
            _logger.LogInformation("Room {RoomId}: {Player} {Name} joined{Host}", room.Id, member.Player, member.DisplayName,
                room.Host == member.Player ? " as host" : "");
            return ClaimResult.Accepted;
        }, out var result, out var error);

        if (!redeemed)
        {
            Reject(request, error == RoomError.RoomNotFound ? DisconnectCode.RoomClosed : DisconnectCode.InvalidTicket);
            return;
        }
        if (result == ClaimResult.Rejected) Reject(request, rejectCode);
    }

    /// <summary>연결 수립 직후: 새 멤버에게 전체 상태를, 기존 멤버에게 참가 알림을 보냅니다.</summary>
    private void HandleMemberConnected(ControlSession session)
    {
        var room = session.Room;
        lock (room.Sync)
        {
            if (session.Detached || room.Removed) return;
            var member = room.FindMember(session.Player);
            if (member is null) return;

            var state = new RoomStateMessage
            {
                RoomId = room.Id,
                Code = room.Code,
                Name = room.Name,
                MaxPlayers = room.MaxPlayers,
                IsOpen = room.IsOpen,
                IsVisible = room.IsVisible,
                HasPassword = room.Password is not null,
                Metadata = new Dictionary<string, string>(room.Metadata),
                Host = room.Host,
                LocalPlayer = member.Player,
            };
            foreach (var m in room.Members) state.Members.Add(m.ToMemberInfo());
            SendControl(session.Peer, state, room.Epoch);
            BroadcastLocked(room, new MemberJoinedMessage { Member = member.ToMemberInfo() }, except: member.Player);
            OnMemberJoinedLocked(room, member);
        }
    }

    private void HandleMemberDisconnected(ControlSession session, DisconnectReason reason)
    {
        var room = session.Room;
        lock (room.Sync)
        {
            if (session.Detached) return;
            session.Detached = true;
            var member = room.FindMember(session.Player);
            if (member is null || member.Peer != session.Peer) return;
            _logger.LogInformation("Room {RoomId}: {Player} disconnected ({Reason})", room.Id, member.Player, reason);
            RemoveMemberLocked(room, member, LeaveReason.Disconnected);
        }
    }

    private void HandleControl(ControlSession session, byte[] data, int offset, int length)
    {
        if (!session.ControlBudget.TryConsume(1, Now))
        {
            session.DroppedControlMessages++;
            Interlocked.Increment(ref Stats.ControlDroppedRateLimited);
            return;
        }
        if (!ControlCodec.TryDecode(data, offset, length, out var header, out var message)) return;

        var room = session.Room;
        lock (room.Sync)
        {
            if (session.Detached || room.Removed) return;
            var member = room.FindMember(session.Player);
            if (member is null) return;
            bool isHost = room.Host == member.Player;

            switch (message)
            {
                case RoomPropertiesMessage props when header.Type == MessageType.SetRoomProperties:
                    if (!isHost)
                    {
                        SendError(session, ServerErrorCode.NotHost, header.Type, "only the host can change room properties");
                        return;
                    }
                    if (props.IsOpen.HasValue) room.IsOpen = props.IsOpen.Value;
                    if (props.IsVisible.HasValue) room.IsVisible = props.IsVisible.Value;
                    if (props.Metadata is not null) room.Metadata = new Dictionary<string, string>(props.Metadata, StringComparer.Ordinal);
                    BroadcastLocked(room, new RoomPropertiesMessage
                    {
                        MessageKind = MessageType.RoomPropertiesChanged,
                        IsOpen = props.IsOpen,
                        IsVisible = props.IsVisible,
                        Metadata = props.Metadata,
                    });
                    break;

                case KickPlayerMessage kick:
                    if (!isHost)
                    {
                        SendError(session, ServerErrorCode.NotHost, header.Type, "only the host can kick players");
                        return;
                    }
                    var target = room.FindMember(kick.Target);
                    if (target is null || target.Player == member.Player)
                    {
                        SendError(session, ServerErrorCode.PlayerNotFound, header.Type, "no such player");
                        return;
                    }
                    room.BannedAccounts.Add(target.AccountId);
                    _logger.LogInformation("Room {RoomId}: {Target} kicked by host", room.Id, target.Player);
                    DetachAndDisconnect(target, DisconnectCode.Kicked);
                    RemoveMemberLocked(room, target, LeaveReason.Kicked);
                    break;

                case LeaveRoomMessage:
                    _logger.LogInformation("Room {RoomId}: {Player} left", room.Id, member.Player);
                    DetachAndDisconnect(member, DisconnectCode.LeftRoom);
                    RemoveMemberLocked(room, member, LeaveReason.Left);
                    break;

                case LinkReportMessage report:
                    HandleLinkReportLocked(room, member, report);
                    break;
            }
        }
    }

    private void HandleLinkReportLocked(Room room, RoomMember member, LinkReportMessage report)
    {
        // 클라이언트가 현재 호스트와의 링크를 보고합니다. 호스트 자신의 보고는 무시합니다.
        if (member.Player == room.Host || report.Remote != room.Host) return;
        member.Link = report.Link;
        member.LinkRttMs = report.RttMs;
        BroadcastLocked(room, new PeerLinkStateMessage { Peer = member.Player, Link = report.Link });
    }

    /// <summary>세션을 이탈 처리된 상태로 표시하고 연결을 끊습니다. 이후 disconnect 이벤트는 무시됩니다.</summary>
    private static void DetachAndDisconnect(RoomMember member, DisconnectCode code)
    {
        if (member.Peer?.Tag is ControlSession session) session.Detached = true;
        member.Peer?.Disconnect(DisconnectData.Create(code));
    }

    /// <summary>
    /// 멤버를 제거하고 알립니다. 호스트였다면 새 호스트를 정하고, 아무도 없으면 룸을 닫습니다.
    /// keepEmptyRoom: 같은 계정의 새 연결로 대체하는 중이라 비어도 룸을 남깁니다(새 연결이 호스트가 되고 epoch가 오름).
    /// </summary>
    private void RemoveMemberLocked(Room room, RoomMember member, LeaveReason reason, bool keepEmptyRoom = false)
    {
        if (!room.Members.Remove(member)) return;
        OnMemberLeftLocked(room, member);
        BroadcastLocked(room, new MemberLeftMessage { Player = member.Player, Reason = reason });

        if (room.Members.Count == 0)
        {
            if (keepEmptyRoom) room.Epoch++; // 이전 호스트의 게임 패킷과 섞이지 않게 새 epoch로 시작합니다.
            else _rooms.RemoveLocked(room, "empty");
            return;
        }
        if (member.Player == room.Host) MigrateHostLocked(room, member.Player);
    }

    private void MigrateHostLocked(Room room, PlayerRef oldHost)
    {
        var next = HostSelector.Pick(room.Members);
        room.Host = next.Player;
        room.Epoch++;
        // 새 호스트와의 게임 링크는 다시 협상해야 하므로 링크 상태를 초기화합니다.
        foreach (var m in room.Members) m.Link = LinkType.None;
        _logger.LogInformation("Room {RoomId}: host migrated {Old} -> {New} (epoch {Epoch})", room.Id, oldHost, next.Player, room.Epoch);
        BroadcastLocked(room, new HostMigrationMessage { NewHost = next.Player, OldHost = oldHost });
        OnHostChangedLocked(room);
    }
}

/// <summary>
/// 새 호스트 선정 규칙:
/// (1) 이전 호스트와 Direct로 연결됐던 멤버 → Relay로 연결됐던 멤버 → 아직 링크가 없던 멤버(참가 중이라 게임 상태가 없음)
/// (2) 서버 RTT가 낮은 멤버 (3) 먼저 참가한 멤버.
/// Direct 링크가 됐다는 것은 그 멤버의 NAT가 펀칭에 협조적일 가능성이 높다는 뜻입니다.
/// </summary>
public static class HostSelector
{
    public static RoomMember Pick(IReadOnlyList<RoomMember> candidates) =>
        candidates
            .OrderBy(m => LinkRank(m.Link))
            .ThenBy(m => m.Peer?.RoundTripTime ?? int.MaxValue)
            .ThenBy(m => m.JoinOrder)
            .First();

    private static int LinkRank(LinkType link) => link switch
    {
        LinkType.DirectInternal or LinkType.DirectExternal => 0,
        LinkType.Relay => 1,
        _ => 2,
    };
}
