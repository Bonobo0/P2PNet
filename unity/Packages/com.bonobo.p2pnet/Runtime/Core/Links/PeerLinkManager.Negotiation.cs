using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using LiteNetLib;

namespace P2PNet
{
    /// <summary>
    /// Direct 우선 링크 협상.
    ///
    /// 클라이언트: ConnectToHost{token}을 받으면 서버에 NatIntroduceRequest를 재시도하며 보냅니다. 펀칭에 성공하면
    /// 그 주소로 ConnectData.Peer(token)를 실어 연결합니다. PunchTimeoutMs 안에 직접 연결이 안 되면 Relay로 폴백합니다.
    ///
    /// 호스트: ExpectPeer{peer, token}을 받으면 같은 token으로 NatIntroduceRequest를 보내 구멍을 뚫고,
    /// 그 token을 가진 연결 요청만 받습니다. 그 외 직접 연결 요청은 모두 거부합니다.
    /// </summary>
    public sealed partial class PeerLinkManager
    {
        /// <summary>연결 중인 직접 피어의 NetPeer.Tag.</summary>
        private sealed class PendingDirect
        {
            public PlayerRef Remote;
            public LinkType Type;
        }

        /// <summary>클라이언트 → 호스트 협상 상태.</summary>
        private sealed class ClientNegotiation
        {
            public PlayerRef Host;
            public string Token;
            public uint Epoch;
            public long Deadline;
            public long NextRequest;
            public NetPeer Connecting;
        }

        /// <summary>호스트가 기다리는 직접 연결.</summary>
        private sealed class ExpectedPeer
        {
            public PlayerRef Player;
            public string Token;
            public uint Epoch;
            public long Deadline;
            public long NextRequest;
            public NatAddressType? PunchedType;
        }

        private ClientNegotiation _clientNegotiation;
        private readonly Dictionary<string, ExpectedPeer> _expected = new Dictionary<string, ExpectedPeer>();
        private readonly List<string> _expiredTokens = new List<string>();

        /// <summary>호스트가 직접 연결을 기다리는 시간. 서버의 펀칭 token 수명(10초)과 맞춥니다.</summary>
        private const int ExpectTimeoutMs = 10000;

        private static long Now => Stopwatch.GetTimestamp();
        private static long Ms(int milliseconds) => milliseconds * Stopwatch.Frequency / 1000;

        /// <summary>협상 중인지 (클라이언트).</summary>
        public bool IsNegotiating => _clientNegotiation != null;

        private void InitNegotiation()
        {
            _control.ConnectToHost += OnConnectToHost;
            _control.ExpectPeer += OnExpectPeer;
            _transport.NatIntroductionSucceeded += OnNatIntroductionSucceeded;
            _transport.ConnectionRequested += OnConnectionRequested;
            _transport.PeerConnected += OnTransportPeerConnected;
        }

        /// <summary>재시도와 타임아웃을 진행합니다. <see cref="RoomConnection.Poll"/>에서 호출됩니다.</summary>
        public void Update()
        {
            _conditioner.Release(_deliver);
            long now = Now;
            var n = _clientNegotiation;
            if (n != null)
            {
                if (now >= n.Deadline)
                {
                    FailNegotiation(n, "punch timeout");
                }
                else if (n.Connecting == null && now >= n.NextRequest)
                {
                    RequestIntroduction(n.Token);
                    n.NextRequest = now + Ms(Settings.PunchRetryIntervalMs);
                }
            }

            if (_expected.Count == 0) return;
            _expiredTokens.Clear();
            foreach (var pair in _expected)
            {
                var e = pair.Value;
                if (now >= e.Deadline)
                {
                    _expiredTokens.Add(pair.Key);
                }
                else if (now >= e.NextRequest)
                {
                    RequestIntroduction(e.Token);
                    e.NextRequest = now + Ms(Settings.PunchRetryIntervalMs);
                }
            }
            foreach (var token in _expiredTokens) _expected.Remove(token);
        }

        private void RequestIntroduction(string token)
        {
            if (Settings.SuppressPunchForTesting || _control.ServerEndPoint == null) return;
            _transport.SendNatIntroduceRequest(_control.ServerEndPoint, token);
        }

        // ---- 클라이언트 ----

        private void OnConnectToHost(ConnectToHostMessage message)
        {
            var room = _control.Room;
            if (IsHost || room == null || message.Host != room.Host) return;
            if (_links.TryGetValue(message.Host, out var existing) && existing is DirectLink && existing.IsConnected) return;
            CancelClientNegotiation();

            if (Settings.ForceRelay)
            {
                SetLink(new RelayLink(_control, message.Host));
                return;
            }

            long now = Now;
            _clientNegotiation = new ClientNegotiation
            {
                Host = message.Host,
                Token = message.Token,
                Epoch = _control.Epoch,
                Deadline = now + Ms(Settings.PunchTimeoutMs),
                NextRequest = now,
            };
            P2PLog.Debug($"negotiating link to host {message.Host}");
            Update();
        }

        private void FailNegotiation(ClientNegotiation n, string reason)
        {
            if (!ReferenceEquals(_clientNegotiation, n)) return;
            _clientNegotiation = null;
            if (n.Connecting != null)
            {
                n.Connecting.Tag = null;
                n.Connecting.Disconnect();
            }
            if (Settings.ForceDirect)
            {
                P2PLog.Warning($"direct link to host {n.Host} failed ({reason}); relay fallback disabled");
                LinkFailed?.Invoke(n.Host, reason);
                return;
            }
            P2PLog.Info($"direct link to host {n.Host} failed ({reason}); using relay");
            if (_control.Room != null && _control.Room.Host == n.Host) SetLink(new RelayLink(_control, n.Host));
        }

        private void CancelClientNegotiation()
        {
            var n = _clientNegotiation;
            _clientNegotiation = null;
            if (n?.Connecting != null)
            {
                n.Connecting.Tag = null;
                if (n.Connecting.ConnectionState != ConnectionState.Disconnected) n.Connecting.Disconnect();
            }
        }

        private void OnNatIntroductionSucceeded(IPEndPoint endPoint, NatAddressType type, string token)
        {
            if (_expected.TryGetValue(token, out var expected))
            {
                // 호스트: 구멍이 뚫렸으니 상대의 연결 요청을 기다립니다. 링크 종류 표시에 씁니다.
                if (expected.PunchedType == null || type == NatAddressType.Internal) expected.PunchedType = type;
                return;
            }

            var n = _clientNegotiation;
            if (n == null || n.Token != token || n.Connecting != null) return;
            // 먼저 도착한 쪽(보통 같은 LAN이면 Internal)으로 연결합니다.
            var linkType = type == NatAddressType.Internal ? LinkType.DirectInternal : LinkType.DirectExternal;
            var peer = _transport.Connect(endPoint, ConnectData.Peer(token, n.Epoch, _control.LocalPlayer).ToArray());
            if (peer == null) return;
            peer.Tag = new PendingDirect { Remote = n.Host, Type = linkType };
            n.Connecting = peer;
            P2PLog.Debug($"punched {type} {endPoint}; connecting directly to host");
        }

        private void OnPendingDirectFailed(PendingDirect pending, DisconnectInfo info)
        {
            var n = _clientNegotiation;
            if (n != null && n.Host == pending.Remote) FailNegotiation(n, $"direct connect failed: {info.Reason}");
        }

        // ---- 호스트 ----

        private void OnExpectPeer(ExpectPeerMessage message)
        {
            if (!IsHost || Settings.ForceRelay) return;
            long now = Now;
            _expected[message.Token] = new ExpectedPeer
            {
                Player = message.Peer,
                Token = message.Token,
                Epoch = _control.Epoch,
                Deadline = now + Ms(ExpectTimeoutMs),
                NextRequest = now,
            };
            Update();
        }

        private void OnConnectionRequested(ConnectionRequest request)
        {
            var raw = request.Data;
            if (!ConnectData.TryRead(raw.RawData, raw.Position, raw.AvailableBytes, out var data) ||
                data.ProtocolVersion != ProtocolInfo.Version || data.Kind != ConnectKind.Peer)
            {
                request.Reject(DisconnectData.Create(DisconnectCode.InvalidRequest));
                return;
            }
            if (!IsHost || !_expected.TryGetValue(data.Token, out var expected) ||
                expected.Player != data.Player || expected.Epoch != data.Epoch || data.Epoch != _control.Epoch ||
                _control.Room == null || !_control.Room.Members.ContainsKey(data.Player))
            {
                request.Reject(DisconnectData.Create(DisconnectCode.InvalidToken));
                return;
            }

            _expected.Remove(data.Token);
            var peer = request.Accept();
            var type = expected.PunchedType == NatAddressType.Internal ? LinkType.DirectInternal : LinkType.DirectExternal;
            peer.Tag = new PendingDirect { Remote = data.Player, Type = type };
        }

        private void OnTransportPeerConnected(NetPeer peer)
        {
            if (!(peer.Tag is PendingDirect pending)) return;
            var link = new DirectLink(peer, pending.Remote, pending.Type);
            peer.Tag = link;
            if (!IsHost)
            {
                var n = _clientNegotiation;
                if (n == null || n.Host != pending.Remote || _control.Room == null || _control.Room.Host != pending.Remote)
                {
                    // 협상이 취소된 뒤 늦게 성립한 연결입니다.
                    peer.Tag = null;
                    peer.Disconnect();
                    return;
                }
                _clientNegotiation = null;
            }
            SetLink(link);
        }

        private void CancelNegotiation(PlayerRef player)
        {
            if (_clientNegotiation != null && _clientNegotiation.Host == player) CancelClientNegotiation();
            _expiredTokens.Clear();
            foreach (var pair in _expected)
                if (pair.Value.Player == player) _expiredTokens.Add(pair.Key);
            foreach (var token in _expiredTokens) _expected.Remove(token);
        }

        private void CancelAllNegotiations()
        {
            CancelClientNegotiation();
            _expected.Clear();
        }
    }
}
