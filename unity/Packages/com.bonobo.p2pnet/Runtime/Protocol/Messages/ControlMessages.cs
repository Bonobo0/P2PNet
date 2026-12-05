using System;
using System.Collections.Generic;
using System.Text;

namespace P2PNet
{
    /// <summary>서버와 클라이언트 사이 제어 메시지.</summary>
    public interface IControlMessage
    {
        MessageType Type { get; }
        void Write(BitWriter writer);
    }

    /// <summary>룸 멤버 정보.</summary>
    public sealed class MemberInfo
    {
        public PlayerRef Player;
        public string AccountId;
        public string DisplayName;
        public LinkType Link;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Player);
            writer.WriteString(AccountId, ProtocolLimits.MaxAccountIdBytes);
            writer.WriteString(DisplayName, ProtocolLimits.MaxDisplayNameBytes);
            writer.WriteByte((byte)Link);
        }

        public static MemberInfo Read(BitReader reader) => new MemberInfo
        {
            Player = reader.ReadPlayerRef(),
            AccountId = reader.ReadString(ProtocolLimits.MaxAccountIdBytes),
            DisplayName = reader.ReadString(ProtocolLimits.MaxDisplayNameBytes),
            Link = ReadLinkType(reader),
        };

        internal static LinkType ReadLinkType(BitReader reader)
        {
            byte value = reader.ReadByte();
            if (value > (byte)LinkType.Relay) throw new ProtocolException("Invalid link type");
            return (LinkType)value;
        }

        public MemberInfo Clone() => (MemberInfo)MemberwiseClone();
        public override string ToString() => $"{Player} {DisplayName} ({Link})";
    }

    /// <summary>룸 메타데이터(문자열 맵) 직렬화와 크기 검증.</summary>
    public static class RoomMetadata
    {
        public static void Write(BitWriter writer, IReadOnlyDictionary<string, string> metadata)
        {
            int count = metadata?.Count ?? 0;
            if (count > ProtocolLimits.MaxMetadataEntries) throw new ArgumentException("Too many metadata entries");
            writer.WriteVarUInt((ulong)count);
            if (metadata == null) return;
            foreach (var pair in metadata)
            {
                writer.WriteString(pair.Key, ProtocolLimits.MaxMetadataKeyBytes);
                writer.WriteString(pair.Value ?? string.Empty, ProtocolLimits.MaxMetadataValueBytes);
            }
        }

        public static Dictionary<string, string> Read(BitReader reader)
        {
            int count = reader.ReadVarUIntBounded(ProtocolLimits.MaxMetadataEntries);
            var result = new Dictionary<string, string>(count, StringComparer.Ordinal);
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                string key = reader.ReadString(ProtocolLimits.MaxMetadataKeyBytes);
                string value = reader.ReadString(ProtocolLimits.MaxMetadataValueBytes) ?? string.Empty;
                if (string.IsNullOrEmpty(key)) throw new ProtocolException("Empty metadata key");
                total += Encoding.UTF8.GetByteCount(key) + Encoding.UTF8.GetByteCount(value);
                if (total > ProtocolLimits.MaxMetadataTotalBytes) throw new ProtocolException("Metadata too large");
                result[key] = value;
            }
            return result;
        }

        /// <summary>메타데이터가 프로토콜 제한 안에 있는지 검사합니다. 실패 이유를 반환합니다(null이면 유효).</summary>
        public static string Validate(IReadOnlyDictionary<string, string> metadata)
        {
            if (metadata == null) return null;
            if (metadata.Count > ProtocolLimits.MaxMetadataEntries) return $"metadata can have at most {ProtocolLimits.MaxMetadataEntries} entries";
            int total = 0;
            foreach (var pair in metadata)
            {
                if (string.IsNullOrEmpty(pair.Key)) return "metadata keys must not be empty";
                int keyBytes = Encoding.UTF8.GetByteCount(pair.Key);
                int valueBytes = Encoding.UTF8.GetByteCount(pair.Value ?? string.Empty);
                if (keyBytes > ProtocolLimits.MaxMetadataKeyBytes) return $"metadata key '{pair.Key}' is too long";
                if (valueBytes > ProtocolLimits.MaxMetadataValueBytes) return $"metadata value for '{pair.Key}' is too long";
                total += keyBytes + valueBytes;
            }
            return total > ProtocolLimits.MaxMetadataTotalBytes ? $"metadata exceeds {ProtocolLimits.MaxMetadataTotalBytes} bytes" : null;
        }
    }

    /// <summary>서버 → 클라이언트: 참가 직후 전체 룸 상태.</summary>
    public sealed class RoomStateMessage : IControlMessage
    {
        public MessageType Type => MessageType.RoomState;
        public string RoomId;
        public string Code;
        public string Name;
        public int MaxPlayers;
        public bool IsOpen;
        public bool IsVisible;
        public bool HasPassword;
        public Dictionary<string, string> Metadata = new Dictionary<string, string>();
        public PlayerRef Host;
        public PlayerRef LocalPlayer;
        public List<MemberInfo> Members = new List<MemberInfo>();

        public void Write(BitWriter writer)
        {
            writer.WriteString(RoomId, ProtocolLimits.MaxRoomIdBytes);
            writer.WriteString(Code, ProtocolLimits.MaxRoomCodeBytes);
            writer.WriteString(Name, ProtocolLimits.MaxRoomNameBytes);
            writer.WriteByte((byte)MaxPlayers);
            writer.WriteBool(IsOpen);
            writer.WriteBool(IsVisible);
            writer.WriteBool(HasPassword);
            RoomMetadata.Write(writer, Metadata);
            writer.WritePlayerRef(Host);
            writer.WritePlayerRef(LocalPlayer);
            writer.WriteVarUInt((ulong)Members.Count);
            foreach (var member in Members) member.Write(writer);
        }

        public static RoomStateMessage Read(BitReader reader)
        {
            var msg = new RoomStateMessage
            {
                RoomId = reader.ReadString(ProtocolLimits.MaxRoomIdBytes),
                Code = reader.ReadString(ProtocolLimits.MaxRoomCodeBytes),
                Name = reader.ReadString(ProtocolLimits.MaxRoomNameBytes),
                MaxPlayers = reader.ReadByte(),
                IsOpen = reader.ReadBool(),
                IsVisible = reader.ReadBool(),
                HasPassword = reader.ReadBool(),
                Metadata = RoomMetadata.Read(reader),
                Host = reader.ReadPlayerRef(),
                LocalPlayer = reader.ReadPlayerRef(),
            };
            int count = reader.ReadVarUIntBounded(ProtocolLimits.MaxMembers);
            for (int i = 0; i < count; i++) msg.Members.Add(MemberInfo.Read(reader));
            return msg;
        }
    }

    /// <summary>서버 → 클라이언트: 새 멤버 참가.</summary>
    public sealed class MemberJoinedMessage : IControlMessage
    {
        public MessageType Type => MessageType.MemberJoined;
        public MemberInfo Member;

        public void Write(BitWriter writer) => Member.Write(writer);
        public static MemberJoinedMessage Read(BitReader reader) => new MemberJoinedMessage { Member = MemberInfo.Read(reader) };
    }

    /// <summary>서버 → 클라이언트: 멤버 이탈.</summary>
    public sealed class MemberLeftMessage : IControlMessage
    {
        public MessageType Type => MessageType.MemberLeft;
        public PlayerRef Player;
        public LeaveReason Reason;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Player);
            writer.WriteByte((byte)Reason);
        }

        public static MemberLeftMessage Read(BitReader reader)
        {
            var msg = new MemberLeftMessage { Player = reader.ReadPlayerRef() };
            byte reason = reader.ReadByte();
            if (reason > (byte)LeaveReason.Kicked) throw new ProtocolException("Invalid leave reason");
            msg.Reason = (LeaveReason)reason;
            return msg;
        }
    }

    /// <summary>
    /// 룸 속성 변경. 클라이언트(호스트) → 서버는 <see cref="MessageType.SetRoomProperties"/>,
    /// 서버 → 클라이언트 브로드캐스트는 <see cref="MessageType.RoomPropertiesChanged"/>.
    /// null 필드는 변경하지 않습니다.
    /// </summary>
    public sealed class RoomPropertiesMessage : IControlMessage
    {
        public MessageType MessageKind = MessageType.SetRoomProperties;
        public MessageType Type => MessageKind;
        public bool? IsOpen;
        public bool? IsVisible;
        public Dictionary<string, string> Metadata;

        public void Write(BitWriter writer)
        {
            writer.WriteBool(IsOpen.HasValue);
            if (IsOpen.HasValue) writer.WriteBool(IsOpen.Value);
            writer.WriteBool(IsVisible.HasValue);
            if (IsVisible.HasValue) writer.WriteBool(IsVisible.Value);
            writer.WriteBool(Metadata != null);
            if (Metadata != null) RoomMetadata.Write(writer, Metadata);
        }

        public static RoomPropertiesMessage Read(BitReader reader, MessageType kind)
        {
            var msg = new RoomPropertiesMessage { MessageKind = kind };
            if (reader.ReadBool()) msg.IsOpen = reader.ReadBool();
            if (reader.ReadBool()) msg.IsVisible = reader.ReadBool();
            if (reader.ReadBool()) msg.Metadata = RoomMetadata.Read(reader);
            return msg;
        }
    }

    /// <summary>서버 → 호스트: 이 token으로 접속할 피어를 기다리라는 지시.</summary>
    public sealed class ExpectPeerMessage : IControlMessage
    {
        public MessageType Type => MessageType.ExpectPeer;
        public PlayerRef Peer;
        public string Token;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Peer);
            writer.WriteString(Token, ProtocolLimits.MaxTokenBytes);
        }

        public static ExpectPeerMessage Read(BitReader reader) => new ExpectPeerMessage
        {
            Peer = reader.ReadPlayerRef(),
            Token = reader.ReadString(ProtocolLimits.MaxTokenBytes),
        };
    }

    /// <summary>서버 → 클라이언트: 이 token으로 호스트에 연결하라는 지시.</summary>
    public sealed class ConnectToHostMessage : IControlMessage
    {
        public MessageType Type => MessageType.ConnectToHost;
        public PlayerRef Host;
        public string Token;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Host);
            writer.WriteString(Token, ProtocolLimits.MaxTokenBytes);
        }

        public static ConnectToHostMessage Read(BitReader reader) => new ConnectToHostMessage
        {
            Host = reader.ReadPlayerRef(),
            Token = reader.ReadString(ProtocolLimits.MaxTokenBytes),
        };
    }

    /// <summary>클라이언트 → 서버: 호스트와의 링크 결과 보고.</summary>
    public sealed class LinkReportMessage : IControlMessage
    {
        public MessageType Type => MessageType.LinkReport;
        public PlayerRef Remote;
        public LinkType Link;
        public int RttMs;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Remote);
            writer.WriteByte((byte)Link);
            writer.WriteVarUInt((ulong)Math.Max(0, Math.Min(RttMs, 60000)));
        }

        public static LinkReportMessage Read(BitReader reader) => new LinkReportMessage
        {
            Remote = reader.ReadPlayerRef(),
            Link = MemberInfo.ReadLinkType(reader),
            RttMs = reader.ReadVarUIntBounded(60000),
        };
    }

    /// <summary>서버 → 전원: 멤버의 링크 상태 변경 알림.</summary>
    public sealed class PeerLinkStateMessage : IControlMessage
    {
        public MessageType Type => MessageType.PeerLinkState;
        public PlayerRef Peer;
        public LinkType Link;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Peer);
            writer.WriteByte((byte)Link);
        }

        public static PeerLinkStateMessage Read(BitReader reader) => new PeerLinkStateMessage
        {
            Peer = reader.ReadPlayerRef(),
            Link = MemberInfo.ReadLinkType(reader),
        };
    }

    /// <summary>서버 → 전원: 호스트 교체. 새 epoch는 헤더에 들어 있습니다.</summary>
    public sealed class HostMigrationMessage : IControlMessage
    {
        public MessageType Type => MessageType.HostMigration;
        public PlayerRef NewHost;
        public PlayerRef OldHost;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(NewHost);
            writer.WritePlayerRef(OldHost);
        }

        public static HostMigrationMessage Read(BitReader reader) => new HostMigrationMessage
        {
            NewHost = reader.ReadPlayerRef(),
            OldHost = reader.ReadPlayerRef(),
        };
    }

    /// <summary>서버 → 클라이언트: 요청 거부.</summary>
    public sealed class ServerErrorMessage : IControlMessage
    {
        public MessageType Type => MessageType.ServerError;
        public ServerErrorCode Code;
        public MessageType RequestType;
        public string Message;

        public void Write(BitWriter writer)
        {
            writer.WriteByte((byte)Code);
            writer.WriteByte((byte)RequestType);
            writer.WriteString(Message, ProtocolLimits.MaxErrorMessageBytes);
        }

        public static ServerErrorMessage Read(BitReader reader) => new ServerErrorMessage
        {
            Code = (ServerErrorCode)reader.ReadByte(),
            RequestType = (MessageType)reader.ReadByte(),
            Message = reader.ReadString(ProtocolLimits.MaxErrorMessageBytes),
        };
    }

    /// <summary>클라이언트(호스트) → 서버: 멤버 강퇴.</summary>
    public sealed class KickPlayerMessage : IControlMessage
    {
        public MessageType Type => MessageType.KickPlayer;
        public PlayerRef Target;

        public void Write(BitWriter writer) => writer.WritePlayerRef(Target);
        public static KickPlayerMessage Read(BitReader reader) => new KickPlayerMessage { Target = reader.ReadPlayerRef() };
    }

    /// <summary>클라이언트 → 서버: 정상 이탈.</summary>
    public sealed class LeaveRoomMessage : IControlMessage
    {
        public MessageType Type => MessageType.LeaveRoom;
        public void Write(BitWriter writer) { }
        public static LeaveRoomMessage Read(BitReader reader) => new LeaveRoomMessage();
    }

    /// <summary>
    /// Relay 헤더. 클라이언트 → 서버에서는 Peer가 목적지, 서버 → 클라이언트에서는 Peer가 출발지입니다.
    /// 헤더 뒤에 바이트 정렬된 payload가 이어집니다.
    /// </summary>
    public struct RelayHeader
    {
        public PlayerRef Peer;
        public Delivery Delivery;

        public void Write(BitWriter writer)
        {
            writer.WritePlayerRef(Peer);
            writer.WriteByte((byte)Delivery);
            writer.AlignToByte();
        }

        public static RelayHeader Read(BitReader reader)
        {
            var header = new RelayHeader { Peer = reader.ReadPlayerRef() };
            byte delivery = reader.ReadByte();
            if (delivery > (byte)Delivery.ReliableSequenced) throw new ProtocolException("Invalid delivery");
            header.Delivery = (Delivery)delivery;
            reader.AlignToByte();
            return header;
        }
    }

    /// <summary>제어 메시지 인코딩/디코딩.</summary>
    public static class ControlCodec
    {
        public static void Encode(BitWriter writer, IControlMessage message, uint epoch)
        {
            new MessageHeader(message.Type, epoch).Write(writer);
            message.Write(writer);
        }

        public static byte[] Encode(IControlMessage message, uint epoch)
        {
            var writer = BitWriter.Rent();
            try
            {
                Encode(writer, message, epoch);
                return writer.ToArray();
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        /// <summary>헤더를 읽은 reader에서 제어 메시지 본문을 읽습니다. 제어 메시지가 아니면 null.</summary>
        public static IControlMessage ReadBody(MessageType type, BitReader reader)
        {
            switch (type)
            {
                case MessageType.RoomState: return RoomStateMessage.Read(reader);
                case MessageType.MemberJoined: return MemberJoinedMessage.Read(reader);
                case MessageType.MemberLeft: return MemberLeftMessage.Read(reader);
                case MessageType.RoomPropertiesChanged: return RoomPropertiesMessage.Read(reader, MessageType.RoomPropertiesChanged);
                case MessageType.SetRoomProperties: return RoomPropertiesMessage.Read(reader, MessageType.SetRoomProperties);
                case MessageType.ExpectPeer: return ExpectPeerMessage.Read(reader);
                case MessageType.ConnectToHost: return ConnectToHostMessage.Read(reader);
                case MessageType.PeerLinkState: return PeerLinkStateMessage.Read(reader);
                case MessageType.HostMigration: return HostMigrationMessage.Read(reader);
                case MessageType.ServerError: return ServerErrorMessage.Read(reader);
                case MessageType.KickPlayer: return KickPlayerMessage.Read(reader);
                case MessageType.LeaveRoom: return LeaveRoomMessage.Read(reader);
                case MessageType.LinkReport: return LinkReportMessage.Read(reader);
                default: return null;
            }
        }

        /// <summary>예외 없이 제어 메시지를 디코딩합니다. 잘못된 데이터면 false.</summary>
        public static bool TryDecode(byte[] buffer, int offset, int length, out MessageHeader header, out IControlMessage message)
        {
            header = default;
            message = null;
            try
            {
                var reader = new BitReader(buffer, offset, length);
                header = MessageHeader.Read(reader);
                message = ReadBody(header.Type, reader);
                return message != null;
            }
            catch (ProtocolException)
            {
                return false;
            }
        }
    }
}
