using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 입력, 예측, Reconciliation, 클라이언트 권한 오브젝트.
    ///
    /// 입력: 로컬 플레이어는 매 순방향 Tick마다 <see cref="ISimulation.WriteInput"/>으로 입력을 만들고 링 버퍼에 보관합니다.
    /// 클라이언트는 최근 3 Tick 입력을 중복해서 보내고, 호스트는 해당 Tick에 그 입력을 씁니다(없으면 직전 입력 반복).
    ///
    /// 예측: 클라이언트는 <see cref="NetworkObjectEntry.Predicted"/> 오브젝트를 자기 입력으로 앞서 시뮬레이션하고
    /// Tick별 상태를 기록합니다. 스냅샷 S가 오면 권위 상태와 기록을 비교해서 다르면 S로 되돌리고 S+1..현재 Tick을 다시 시뮬레이션합니다.
    ///
    /// 클라이언트 권한: 클라이언트가 State Authority인 오브젝트는 그 클라이언트가 시뮬레이션하고 ClientObjectState로 호스트에 보냅니다.
    /// 호스트는 적용한 뒤 다른 클라이언트에게 스냅샷으로 전달합니다.
    /// </summary>
    public sealed partial class NetworkSession
    {
        private const int RedundantInputs = 3;

        private readonly InputRing _localInputs = new InputRing();
        private readonly PredictionHistory _predictionHistory = new PredictionHistory();
        private readonly BitWriter _inputWriter = new BitWriter(ClientInputCodec.MaxInputBytes);
        private readonly BitWriter _stateWriter = new BitWriter(256);
        private readonly List<NetworkObjectEntry> _predicted = new List<NetworkObjectEntry>();

        /// <summary>게임 시뮬레이션 콜백. 없으면 Tick만 진행합니다.</summary>
        public ISimulation Simulation { get; set; }

        /// <summary>보정 재시뮬레이션 중인지. 1회성 이벤트(사운드, 파티클)는 <see cref="IsForward"/>일 때만 내세요.</summary>
        public bool IsResimulation { get; private set; }

        public bool IsForward => !IsResimulation;

        /// <summary>클라이언트: 재시뮬레이션 전 예측 frontier Tick (순방향으로 가장 앞선 Tick).</summary>
        public Tick PredictedTick { get; private set; }

        public PredictionStats Prediction { get; } = new PredictionStats();

        /// <summary>
        /// 호스트: 클라이언트의 State Authority 요청을 승인할지 결정합니다. null이면 기본 정책을 씁니다
        /// (호스트 권한 오브젝트이고 요청자가 그 오브젝트의 Input Authority일 때만 승인).
        /// Input Authority가 없는 오브젝트를 클라이언트가 가져가게 하려면 이 필터로 명시적으로 허용해야 합니다.
        /// </summary>
        public Func<PlayerRef, NetworkObjectEntry, bool> AuthorityRequestFilter { get; set; }

        // ---- 입력 조회 (Simulate 안에서) ----

        /// <summary>
        /// 현재 시뮬레이션 Tick의 플레이어 입력을 가져옵니다. 호스트는 모든 플레이어, 클라이언트는 자기 입력만 알 수 있습니다.
        /// </summary>
        public bool TryGetInput(PlayerRef player, out BitReader input)
        {
            input = null;
            if (!player.IsValid) return false;
            if (player == LocalPlayer)
            {
                if (!_localInputs.TryGet(Tick, out var buffer, out int length)) return false;
                input = new BitReader(buffer, 0, length);
                return true;
            }
            if (!IsHost || !_clients.TryGetValue(player, out var client) || client.CurrentInputLength < 0) return false;
            input = new BitReader(client.CurrentInput, 0, client.CurrentInputLength);
            return true;
        }

        public bool TryGetInput<T>(PlayerRef player, out T input) where T : struct, INetworkInput
        {
            input = default;
            if (!TryGetInput(player, out BitReader reader)) return false;
            try
            {
                input.Read(reader);
                return true;
            }
            catch (ProtocolException)
            {
                input = default;
                return false;
            }
        }

        /// <summary>오브젝트의 Input Authority 플레이어 입력.</summary>
        public bool TryGetInput<T>(NetworkObjectEntry entry, out T input) where T : struct, INetworkInput =>
            TryGetInput(entry.Meta.InputAuthority, out input);

        // ---- 권한 이양 (클라이언트 API) ----

        /// <summary>클라이언트: 오브젝트의 State Authority를 요청합니다. 호스트가 승인하면 다음 스냅샷의 메타로 반영됩니다.</summary>
        public void RequestStateAuthority(NetworkId id) => SendAuthorityRequest(id, take: true);

        /// <summary>클라이언트: State Authority를 호스트에 돌려줍니다.</summary>
        public void ReleaseStateAuthority(NetworkId id) => SendAuthorityRequest(id, take: false);

        private void SendAuthorityRequest(NetworkId id, bool take)
        {
            if (IsHost) throw new InvalidOperationException("the host already owns host-authority objects; use SetAuthority");
            var room = Connection.Room;
            if (room == null) return;
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.AuthorityRequest, Connection.Control.Epoch).Write(writer);
                new AuthorityRequestMessage { Object = id, Take = take }.Write(writer);
                Connection.Links.Send(room.Host, writer.AsSpan(), Delivery.ReliableOrdered);
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        // ---- 호스트 Tick ----

        private void SimulateHostTick()
        {
            CaptureLocalInput(Tick);
            foreach (var client in _clients.Values) ConsumeClientInput(client, Tick);
            Simulation?.Simulate(Tick);
        }

        private void ConsumeClientInput(RemoteClient client, Tick tick)
        {
            if (client.Inputs.TryGet(tick, out var buffer, out int length))
            {
                Buffer.BlockCopy(buffer, 0, client.CurrentInput, 0, length);
                client.CurrentInputLength = length;
                client.LastProcessedInput = tick;
            }
            else if (client.CurrentInputLength >= 0)
            {
                Prediction.RepeatedInputs++; // 직전 입력을 그대로 씁니다.
            }
        }

        private void HandleClientInputBody(RemoteClient client, ClientInputHeader header, BitReader reader)
        {
            reader.AlignToByte();
            int count = reader.ReadByte();
            if (count > ClientInputCodec.MaxRedundantInputs) throw new ProtocolException("Too many inputs");
            for (int i = 0; i < count; i++)
            {
                ClientInputCodec.ReadEntry(reader, out int back, out var input);
                Tick tick = header.ClientTick - back;
                if (!tick.IsValid) continue;
                if (tick <= Tick)
                {
                    // 이미 시뮬레이션한 Tick의 입력. 처음 받는 것이면 늦은 입력으로 셉니다.
                    if (!client.Inputs.Contains(tick) && tick > client.LastProcessedInput) Prediction.LateInputs++;
                    continue;
                }
                if (tick - Tick > client.Inputs.Capacity / 2) continue; // 비정상적으로 먼 미래
                if (!client.Inputs.Contains(tick)) client.Inputs.Set(tick, input);
            }
        }

        private void HandleClientObjectState(PlayerRef from, BitReader reader)
        {
            var tick = new Tick(reader.ReadVarUIntBounded(int.MaxValue));
            reader.AlignToByte();
            int count = reader.ReadByte();
            if (count > ClientObjectStateCodec.MaxObjectsPerPacket) throw new ProtocolException("Too many objects");
            for (int i = 0; i < count; i++)
            {
                ClientObjectStateCodec.ReadEntry(reader, out var id, out var state);
                if (!Objects.TryGet(id, out var entry) || entry.Meta.StateAuthority != from) continue; // 권한 없는 쓰기 거부
                if (tick <= entry.LatestStateTick) continue;
                entry.LatestStateTick = tick;
                var bytes = state.ToArray();
                entry.Handler.ReadState(new BitReader(bytes), tick);
                Prediction.ClientStatesApplied++;
            }
        }

        private void HandleAuthorityRequest(PlayerRef from, AuthorityRequestMessage request)
        {
            if (!Objects.TryGet(request.Object, out var entry))
            {
                Prediction.AuthorityRequestsDenied++;
                return;
            }
            var meta = entry.Meta;
            if (request.Take)
            {
                bool allowed = AuthorityRequestFilter?.Invoke(from, entry)
                               ?? (meta.IsHostAuthority && meta.InputAuthority.IsValid && meta.InputAuthority == from);
                if (!allowed || (!meta.IsHostAuthority && meta.StateAuthority != from))
                {
                    Prediction.AuthorityRequestsDenied++;
                    return;
                }
                meta.StateAuthority = from;
            }
            else
            {
                if (meta.StateAuthority != from)
                {
                    Prediction.AuthorityRequestsDenied++;
                    return;
                }
                meta.StateAuthority = PlayerRef.None;
            }
            Prediction.AuthorityRequestsApproved++;
            entry.LatestStateTick = Tick; // 이전 소유자의 늦은 상태 패킷을 무시하기 위한 기준
            Objects.SetMeta(entry, meta);
        }

        // ---- 클라이언트 Tick ----

        private void SimulateClientTick()
        {
            CaptureLocalInput(Tick);
            Simulation?.Simulate(Tick);
            RecordPrediction(Tick);
        }

        private void CaptureLocalInput(Tick tick)
        {
            _inputWriter.Reset();
            Simulation?.WriteInput(tick, _inputWriter);
            if (_inputWriter.ByteLength > ClientInputCodec.MaxInputBytes)
                throw new InvalidOperationException($"input is {_inputWriter.ByteLength} bytes (max {ClientInputCodec.MaxInputBytes})");
            _localInputs.Set(tick, _inputWriter.AsSpan());
        }

        private void CollectPredicted()
        {
            _predicted.Clear();
            foreach (var entry in Objects.All)
                if (entry.Predicted && !(entry.Meta.StateAuthority.IsValid && entry.Meta.StateAuthority == LocalPlayer))
                    _predicted.Add(entry);
        }

        private void RecordPrediction(Tick tick)
        {
            CollectPredicted();
            if (_predicted.Count == 0) return;
            var record = _predictionHistory.Begin(tick);
            foreach (var entry in _predicted)
            {
                _stateWriter.Reset();
                entry.Handler.WriteState(_stateWriter);
                record[entry.Id] = _stateWriter.ToArray();
            }
        }

        private void WriteInputPacket(BitWriter writer)
        {
            new MessageHeader(MessageType.ClientInput, Connection.Control.Epoch).Write(writer);
            new ClientInputHeader { ClientTick = Tick, AckSnapshot = LatestSnapshotTick }.Write(writer);
            writer.AlignToByte();
            int count = 0;
            for (int back = 0; back < RedundantInputs; back++)
                if (_localInputs.Contains(Tick - back)) count++;
            writer.WriteByte((byte)count);
            for (int back = 0; back < RedundantInputs; back++)
                if (_localInputs.TryGet(Tick - back, out var buffer, out int length))
                    ClientInputCodec.WriteEntry(writer, back, new ReadOnlySpan<byte>(buffer, 0, length));
        }

        /// <summary>클라이언트가 State Authority인 오브젝트 상태를 호스트에 보냅니다(매 Tick).</summary>
        private void SendClientObjectStates()
        {
            var room = Connection.Room;
            if (room == null) return;
            _owned.Clear();
            foreach (var entry in Objects.All)
            {
                if (!(entry.Meta.StateAuthority.IsValid && entry.Meta.StateAuthority == LocalPlayer)) continue;
                _stateWriter.Reset();
                entry.Handler.WriteState(_stateWriter);
                _owned.Add((entry.Id, _stateWriter.ToArray()));
            }
            if (_owned.Count == 0) return;

            var writer = BitWriter.Rent();
            try
            {
                int start = 0;
                while (start < _owned.Count)
                {
                    // 패킷 하나에 들어가는 만큼 묶습니다.
                    int end = start, size = 16;
                    while (end < _owned.Count && end - start < ClientObjectStateCodec.MaxObjectsPerPacket &&
                           (end == start || size + _owned[end].State.Length + 8 <= ProtocolLimits.MaxGamePacketBytes))
                    {
                        size += _owned[end].State.Length + 8;
                        end++;
                    }
                    writer.Reset();
                    new MessageHeader(MessageType.ClientObjectState, Connection.Control.Epoch).Write(writer);
                    writer.WriteVarUInt((ulong)Tick.Raw);
                    writer.AlignToByte();
                    writer.WriteByte((byte)(end - start));
                    for (int i = start; i < end; i++) ClientObjectStateCodec.WriteEntry(writer, _owned[i].Id, _owned[i].State);
                    if (Connection.Links.Send(room.Host, writer.AsSpan(), Delivery.Unreliable)) Stats.BytesSent += writer.ByteLength;
                    start = end;
                }
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        private readonly List<(NetworkId Id, byte[] State)> _owned = new List<(NetworkId Id, byte[] State)>();

        private static bool PredictionMatches(NetworkObjectEntry entry, byte[] predicted, byte[] authoritative) =>
            entry.Handler is IPredictionComparer comparer
                ? comparer.PredictionMatches(predicted, authoritative)
                : predicted.AsSpan().SequenceEqual(authoritative);

        // ---- Reconciliation ----

        /// <summary>
        /// 스냅샷 S 적용 직후: Predicted 오브젝트의 권위 상태와 S 시점 예측을 비교하고, 다르면 되돌려서 다시 시뮬레이션합니다.
        /// </summary>
        private void Reconcile(Tick snapshotTick)
        {
            CollectPredicted();
            if (_predicted.Count == 0) return;
            var predictedAtS = _predictionHistory.Get(snapshotTick);
            bool mismatch = predictedAtS == null || snapshotTick >= Tick;
            if (!mismatch)
            {
                foreach (var entry in _predicted)
                {
                    if (entry.LatestState == null || entry.LatestStateTick != snapshotTick ||
                        !predictedAtS.TryGetValue(entry.Id, out var predicted) ||
                        !PredictionMatches(entry, predicted, entry.LatestState))
                    {
                        mismatch = true;
                        break;
                    }
                }
            }
            if (!mismatch) return;

            Prediction.Mispredictions++;
            foreach (var entry in _predicted)
                if (entry.LatestState != null) entry.Handler.ReadState(new BitReader(entry.LatestState), snapshotTick);

            Tick frontier = Tick;
            int replay = frontier - snapshotTick;
            if (replay <= 0)
            {
                RecordPrediction(snapshotTick);
                return;
            }
            if (replay > Settings.MaxResimulationTicks)
            {
                // 너무 멀면 권위 상태로 맞추고 재시뮬레이션을 생략합니다(예측 기록도 초기화).
                Prediction.Snaps++;
                _predictionHistory.Clear();
                return;
            }

            RecordPrediction(snapshotTick);
            IsResimulation = true;
            try
            {
                for (Tick t = snapshotTick + 1; t <= frontier; t += 1)
                {
                    Tick = t;
                    Simulation?.Simulate(t);
                    RecordPrediction(t);
                    Prediction.ResimulatedTicks++;
                }
            }
            finally
            {
                IsResimulation = false;
                Tick = frontier;
            }
        }
    }
}
