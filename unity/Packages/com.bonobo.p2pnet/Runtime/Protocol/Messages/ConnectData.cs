namespace P2PNet
{
    /// <summary>
    /// LiteNetLib 연결 요청에 실어 보내는 데이터.
    /// Control: 서버에 joinTicket 제출. Peer: 호스트에 펀칭 token 제출.
    /// </summary>
    public sealed class ConnectData
    {
        public int ProtocolVersion = P2PNet.ProtocolInfo.Version;
        public ConnectKind Kind;
        public string Token;
        public uint Epoch;
        public PlayerRef Player;

        public static ConnectData Control(string joinTicket) => new ConnectData { Kind = ConnectKind.Control, Token = joinTicket };

        public static ConnectData Peer(string punchToken, uint epoch, PlayerRef player) =>
            new ConnectData { Kind = ConnectKind.Peer, Token = punchToken, Epoch = epoch, Player = player };

        public void Write(BitWriter writer)
        {
            writer.WriteVarUInt((ulong)ProtocolVersion);
            writer.WriteByte((byte)Kind);
            writer.WriteString(Token, ProtocolLimits.MaxTokenBytes);
            writer.WriteVarUInt(Epoch);
            writer.WritePlayerRef(Player);
        }

        public byte[] ToArray()
        {
            var writer = BitWriter.Rent();
            try
            {
                Write(writer);
                return writer.ToArray();
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        public static ConnectData Read(BitReader reader)
        {
            var data = new ConnectData
            {
                ProtocolVersion = reader.ReadVarUIntBounded(int.MaxValue),
                Kind = (ConnectKind)reader.ReadByte(),
            };
            if (data.Kind != ConnectKind.Control && data.Kind != ConnectKind.Peer)
                throw new ProtocolException("Unknown connect kind");
            data.Token = reader.ReadString(ProtocolLimits.MaxTokenBytes);
            data.Epoch = reader.ReadVarUInt32();
            data.Player = reader.ReadPlayerRef();
            return data;
        }

        public static bool TryRead(byte[] buffer, int offset, int length, out ConnectData data)
        {
            try
            {
                data = Read(new BitReader(buffer, offset, length));
                return !string.IsNullOrEmpty(data.Token);
            }
            catch (ProtocolException)
            {
                data = null;
                return false;
            }
        }
    }

    /// <summary>연결 종료/거부 시 AdditionalData로 보내는 1바이트 코드 도우미.</summary>
    public static class DisconnectData
    {
        public static byte[] Create(DisconnectCode code) => new[] { (byte)code };

        public static DisconnectCode Parse(byte[] data, int offset, int length) =>
            length >= 1 && data != null ? (DisconnectCode)data[offset] : DisconnectCode.None;
    }
}
