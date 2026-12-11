using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace P2PNet
{
    /// <summary>
    /// Steam 모드에서 룸 정보를 싣는 Steam 로비 데이터의 키와 인코딩(docs/protocol.md 8장).
    /// 로비 데이터는 로비 소유자(호스트)만 쓸 수 있고, 멤버 데이터는 그 멤버만 쓸 수 있습니다.
    /// 읽은 값은 신뢰하지 않습니다. 형식이 틀리면 무시합니다.
    /// </summary>
    public static class SteamLobbyData
    {
        /// <summary>앱 키. 같은 Steam App ID를 쓰는 다른 게임의 로비와 섞이지 않게 검색 조건으로 씁니다.</summary>
        public const string KeyApp = "p2p.app";

        /// <summary><see cref="ProtocolInfo.Version"/>.</summary>
        public const string KeyVersion = "p2p.v";

        /// <summary>공유용 룸 코드.</summary>
        public const string KeyCode = "p2p.code";

        public const string KeyName = "p2p.name";

        /// <summary>참가 허용 여부 ("1"/"0").</summary>
        public const string KeyOpen = "p2p.open";

        /// <summary>룸 목록과 빠른 참가에 나오는지 ("1"/"0").</summary>
        public const string KeyVisible = "p2p.vis";

        /// <summary>룸 제어 상태(epoch, 호스트, PlayerRef 표). <see cref="SteamRoomState"/>.</summary>
        public const string KeyState = "p2p.state";

        /// <summary>강퇴된 SteamID 목록(쉼표 구분).</summary>
        public const string KeyBans = "p2p.ban";

        /// <summary>룸 메타데이터 키 접두사. 뒤에 <see cref="EncodeMetadataKey"/>로 바꾼 키가 붙습니다.</summary>
        public const string MetadataPrefix = "p2p.m.";

        /// <summary>
        /// 룸 비밀번호 솔트(hex 32자). 값이 있으면 비밀번호 룸입니다. 비밀번호와 거기서 나온 키는 어디에도 적지 않습니다.
        /// </summary>
        public const string KeyPassword = "p2p.pw";

        /// <summary>로비 종류(<see cref="SteamLobbyType"/> 값, "0"-"3"). 없으면 Public로 봅니다.</summary>
        public const string KeyType = "p2p.type";

        /// <summary>입장 거부 목록: <c>steamId:nonce:사유</c> 쉼표 구분, 최근 것이 뒤. 사유는 <see cref="SteamDenyReason"/>.</summary>
        public const string KeyDenied = "p2p.deny";

        /// <summary>멤버 데이터: "프로토콜 버전.입장 nonce". 호스트는 이 값이 있는 멤버만 받아들입니다.</summary>
        public const string MemberKeyJoin = "p2p.j";

        /// <summary>멤버 데이터: 비밀번호 룸의 입장 증명(hex 32자). <see cref="ComputeJoinProof"/>.</summary>
        public const string MemberKeyProof = "p2p.jp";

        /// <summary>
        /// 멤버 데이터: 친구 전용/비공개 룸에서 이 멤버가 보증하는 입장 대기자(이 멤버의 Steam 친구) SteamID 목록(쉼표 구분).
        /// </summary>
        public const string MemberKeyVouch = "p2p.f";

        public const int MaxBans = 64;
        public const int MaxDenied = 32;
        public const int MaxVouches = 16;

        /// <summary>룸 비밀번호 최대 길이(문자). 서버 모드와 같습니다.</summary>
        public const int MaxPasswordLength = 64;

        /// <summary>룸 비밀번호 키를 만드는 PBKDF2-HMAC-SHA256 반복 횟수. 서버 모드와 같습니다.</summary>
        public const int PasswordIterations = 20000;

        private const int SaltBytes = 16;
        private const int KeyBytes = 32;
        private const int ProofBytes = 16;

        /// <summary>서버 모드와 같은 룸 코드 알파벳(헷갈리는 0/O, 1/I 제외).</summary>
        public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        public const int CodeLength = 6;
        public const int MaxRoomNameLength = 32;

        private const string Hex = "0123456789abcdef";

        // ---- 메타데이터 키 ----

        /// <summary>
        /// 메타데이터 키를 로비 데이터 키로 바꿉니다. 소문자, 숫자, '_', '-'는 그대로 두고 나머지는 UTF-8 바이트마다 %hh로 씁니다.
        /// (Steam이 키의 대소문자를 구분하지 않아도 서로 다른 키가 겹치지 않게 하려는 것입니다.)
        /// </summary>
        public static string EncodeMetadataKey(string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("metadata key is required", nameof(key));
            var builder = new StringBuilder(MetadataPrefix, MetadataPrefix.Length + key.Length * 3);
            foreach (byte b in Encoding.UTF8.GetBytes(key))
            {
                char c = (char)b;
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-') builder.Append(c);
                else builder.Append('%').Append(Hex[b >> 4]).Append(Hex[b & 0xF]);
            }
            return builder.ToString();
        }

        /// <summary>로비 데이터 키가 메타데이터 키면 원래 키를 돌려줍니다.</summary>
        public static bool TryDecodeMetadataKey(string lobbyKey, out string key)
        {
            key = null;
            if (lobbyKey == null || !lobbyKey.StartsWith(MetadataPrefix, StringComparison.OrdinalIgnoreCase)) return false;
            int length = lobbyKey.Length - MetadataPrefix.Length;
            if (length == 0 || length > ProtocolLimits.MaxMetadataKeyBytes * 3) return false;
            var bytes = new byte[length];
            int count = 0;
            for (int i = MetadataPrefix.Length; i < lobbyKey.Length; i++)
            {
                char c = lobbyKey[i];
                if (c == '%')
                {
                    if (i + 2 >= lobbyKey.Length) return false;
                    int high = HexValue(lobbyKey[i + 1]), low = HexValue(lobbyKey[i + 2]);
                    if (high < 0 || low < 0) return false;
                    bytes[count++] = (byte)((high << 4) | low);
                    i += 2;
                    continue;
                }
                char lower = c < 0x80 ? char.ToLowerInvariant(c) : c;
                if (!((lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9') || lower == '_' || lower == '-')) return false;
                bytes[count++] = (byte)lower;
            }
            if (count == 0 || count > ProtocolLimits.MaxMetadataKeyBytes) return false;
            try
            {
                key = new UTF8Encoding(false, true).GetString(bytes, 0, count);
                return key.Length > 0;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        // ---- 입장 표시 (멤버 데이터) ----

        /// <summary>입장마다 새로 만드는 값(hex 8자). 같은 계정이 나갔다 다시 들어온 것을 구분합니다.</summary>
        public static string NewNonce()
        {
            var bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var chars = new char[8];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = Hex[bytes[i] >> 4];
                chars[i * 2 + 1] = Hex[bytes[i] & 0xF];
            }
            return new string(chars);
        }

        public static string FormatJoin(string nonce) => ProtocolInfo.Version.ToString(CultureInfo.InvariantCulture) + "." + nonce;

        public static bool TryParseJoin(string value, out int version, out string nonce)
        {
            version = 0;
            nonce = null;
            if (string.IsNullOrEmpty(value) || value.Length > 32) return false;
            int dot = value.IndexOf('.');
            if (dot <= 0 || dot == value.Length - 1) return false;
            if (!int.TryParse(value.Substring(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out version)) return false;
            string rest = value.Substring(dot + 1);
            if (!IsNonce(rest)) return false;
            nonce = rest;
            return true;
        }

        internal static bool IsNonce(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 16) return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        // ---- 강퇴 목록 ----

        public static string FormatBans(IReadOnlyList<ulong> bans) => FormatIds(bans, MaxBans);

        /// <summary>강퇴 목록을 읽습니다. 형식이 틀린 항목은 건너뜁니다.</summary>
        public static void ParseBans(string value, List<ulong> bans) => ParseIds(value, bans, MaxBans);

        /// <summary>SteamID 목록을 쉼표로 이어 씁니다. max개를 넘으면 앞쪽(오래된 것)을 버립니다.</summary>
        public static string FormatIds(IReadOnlyList<ulong> ids, int max)
        {
            var builder = new StringBuilder();
            int start = Math.Max(0, ids.Count - max);
            for (int i = start; i < ids.Count; i++)
            {
                if (builder.Length > 0) builder.Append(',');
                builder.Append(ids[i].ToString(CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        /// <summary>쉼표로 이은 SteamID 목록을 읽습니다. 형식이 틀린 항목과 중복은 건너뜁니다.</summary>
        public static void ParseIds(string value, List<ulong> ids, int max)
        {
            ids.Clear();
            if (string.IsNullOrEmpty(value) || value.Length > max * 21) return;
            foreach (string part in value.Split(','))
            {
                if (ids.Count >= max) break;
                if (ulong.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id != 0 && !ids.Contains(id))
                    ids.Add(id);
            }
        }

        // ---- 입장 거부 목록 ----

        public static string FormatDenied(IReadOnlyList<SteamDenial> denied)
        {
            var builder = new StringBuilder();
            int start = Math.Max(0, denied.Count - MaxDenied);
            for (int i = start; i < denied.Count; i++)
            {
                if (builder.Length > 0) builder.Append(',');
                builder.Append(denied[i].Id.ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(denied[i].Nonce).Append(':').Append((char)denied[i].Reason);
            }
            return builder.ToString();
        }

        /// <summary>입장 거부 목록을 읽습니다. 형식이 틀린 항목은 건너뜁니다.</summary>
        public static void ParseDenied(string value, List<SteamDenial> denied)
        {
            denied.Clear();
            if (string.IsNullOrEmpty(value) || value.Length > MaxDenied * 40) return;
            foreach (string part in value.Split(','))
            {
                if (denied.Count >= MaxDenied) break;
                string[] fields = part.Split(':');
                if (fields.Length != 3 || fields[2].Length != 1) continue;
                if (!ulong.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0) continue;
                if (!IsNonce(fields[1])) continue;
                var reason = (SteamDenyReason)fields[2][0];
                if (reason != SteamDenyReason.WrongPassword && reason != SteamDenyReason.PasswordLocked &&
                    reason != SteamDenyReason.NotFriend && reason != SteamDenyReason.NotInvited) continue;
                denied.Add(new SteamDenial(id, fields[1], reason));
            }
        }

        // ---- 룸 비밀번호 ----

        /// <summary>새 비밀번호 솔트(hex 32자).</summary>
        public static string NewSalt()
        {
            var bytes = new byte[SaltBytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return ToHex(bytes, bytes.Length);
        }

        public static bool TryParseSalt(string value, out byte[] salt)
        {
            salt = null;
            if (value == null || value.Length != SaltBytes * 2) return false;
            var bytes = new byte[SaltBytes];
            for (int i = 0; i < SaltBytes; i++)
            {
                int high = HexValue(value[i * 2]), low = HexValue(value[i * 2 + 1]);
                if (high < 0 || low < 0) return false;
                bytes[i] = (byte)((high << 4) | low);
            }
            salt = bytes;
            return true;
        }

        /// <summary>
        /// 비밀번호와 솔트로 룸 키를 만듭니다: PBKDF2-HMAC-SHA256(UTF-8 비밀번호, 솔트, <see cref="PasswordIterations"/>, 32바이트).
        /// 비밀번호를 아는 피어만 같은 키를 가집니다.
        /// </summary>
        public static byte[] DerivePasswordKey(string password, byte[] salt)
        {
            if (password == null) throw new ArgumentNullException(nameof(password));
            if (salt == null) throw new ArgumentNullException(nameof(salt));
            return Pbkdf2Sha256(Encoding.UTF8.GetBytes(password), salt, PasswordIterations, KeyBytes);
        }

        /// <summary>
        /// 입장 증명: HMAC-SHA256(룸 키, "p2pnet-join\n{로비}\n{SteamID}\n{nonce}")의 앞 16바이트(hex 32자).
        /// 계정과 입장 nonce에 묶여서, 다른 사람의 증명을 그대로 가져다 쓸 수 없습니다.
        /// </summary>
        public static string ComputeJoinProof(byte[] key, ulong lobby, ulong member, string nonce)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            string message = "p2pnet-join\n" + lobby.ToString(CultureInfo.InvariantCulture) + "\n" +
                             member.ToString(CultureInfo.InvariantCulture) + "\n" + nonce;
            using (var hmac = new HMACSHA256(key))
                return ToHex(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)), ProofBytes);
        }

        /// <summary>입장 증명을 확인합니다. 비교 시간은 값과 상관없이 같습니다.</summary>
        public static bool VerifyJoinProof(byte[] key, ulong lobby, ulong member, string nonce, string proof)
        {
            if (key == null || proof == null || proof.Length != ProofBytes * 2) return false;
            string expected = ComputeJoinProof(key, lobby, member, nonce);
            int difference = 0;
            for (int i = 0; i < expected.Length; i++) difference |= expected[i] ^ char.ToLowerInvariant(proof[i]);
            return difference == 0;
        }

        internal static byte[] Pbkdf2Sha256(byte[] password, byte[] salt, int iterations, int length)
        {
            var result = new byte[length];
            var input = new byte[salt.Length + 4];
            Buffer.BlockCopy(salt, 0, input, 0, salt.Length);
            using (var hmac = new HMACSHA256(password))
            {
                int offset = 0;
                for (int block = 1; offset < length; block++)
                {
                    input[salt.Length] = (byte)(block >> 24);
                    input[salt.Length + 1] = (byte)(block >> 16);
                    input[salt.Length + 2] = (byte)(block >> 8);
                    input[salt.Length + 3] = (byte)block;
                    byte[] u = hmac.ComputeHash(input);
                    var t = (byte[])u.Clone();
                    for (int i = 1; i < iterations; i++)
                    {
                        u = hmac.ComputeHash(u);
                        for (int j = 0; j < t.Length; j++) t[j] ^= u[j];
                    }
                    int count = Math.Min(t.Length, length - offset);
                    Buffer.BlockCopy(t, 0, result, offset, count);
                    offset += count;
                }
            }
            return result;
        }

        private static string ToHex(byte[] bytes, int count)
        {
            var chars = new char[count * 2];
            for (int i = 0; i < count; i++)
            {
                chars[i * 2] = Hex[bytes[i] >> 4];
                chars[i * 2 + 1] = Hex[bytes[i] & 0xF];
            }
            return new string(chars);
        }

        // ---- 로비 종류 ----

        /// <summary>로비 데이터의 로비 종류. 없거나 형식이 틀리면 null.</summary>
        public static SteamLobbyType? ReadType(ISteamPlatform platform, ulong lobby)
        {
            string value = platform.GetLobbyData(lobby, KeyType);
            if (value == null || value.Length != 1 || value[0] < '0' || value[0] > '3') return null;
            return (SteamLobbyType)(value[0] - '0');
        }

        public static string FormatType(SteamLobbyType type) => ((int)type).ToString(CultureInfo.InvariantCulture);

        /// <summary>친구 전용/비공개 룸: 호스트가 Steam 친구 관계로 입장을 가립니다.</summary>
        public static bool IsRestricted(SteamLobbyType? type) => type == SteamLobbyType.FriendsOnly || type == SteamLobbyType.Private;

        // ---- 룸 코드와 이름 ----

        public static string NewCode()
        {
            var bytes = new byte[CodeLength];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var chars = new char[CodeLength];
            // 알파벳이 32자라 하위 5비트를 그대로 쓰면 치우침이 없습니다.
            for (int i = 0; i < CodeLength; i++) chars[i] = CodeAlphabet[bytes[i] & 31];
            return new string(chars);
        }

        /// <summary>사용자가 입력한 코드를 정규화합니다(대문자, 공백과 '-' 제거). 형식이 틀리면 null.</summary>
        public static string NormalizeCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            var builder = new StringBuilder(CodeLength);
            foreach (char c in code)
            {
                if (c == ' ' || c == '-') continue;
                char upper = char.ToUpperInvariant(c);
                if (CodeAlphabet.IndexOf(upper) < 0 || builder.Length >= CodeLength) return null;
                builder.Append(upper);
            }
            return builder.Length == CodeLength ? builder.ToString() : null;
        }

        /// <summary>룸 이름에서 앞뒤 공백과 제어 문자를 지우고 길이를 맞춥니다. 남는 것이 없으면 null.</summary>
        public static string SanitizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var builder = new StringBuilder(name.Length);
            foreach (char c in name)
                if (!char.IsControl(c)) builder.Append(c);
            string cleaned = builder.ToString().Trim();
            if (cleaned.Length == 0) return null;
            return cleaned.Length > MaxRoomNameLength ? cleaned.Substring(0, MaxRoomNameLength).TrimEnd() : cleaned;
        }

        // ---- 룸 요약 ----

        /// <summary>로비 데이터에서 룸 정보를 읽습니다. P2PNet 로비가 아니면(버전 키 없음) null.</summary>
        public static RoomSummary ReadSummary(ISteamPlatform platform, ulong lobby, List<KeyValuePair<string, string>> buffer = null)
        {
            if (string.IsNullOrEmpty(platform.GetLobbyData(lobby, KeyVersion))) return null;
            return new RoomSummary
            {
                RoomId = lobby.ToString(CultureInfo.InvariantCulture),
                Code = platform.GetLobbyData(lobby, KeyCode),
                Name = platform.GetLobbyData(lobby, KeyName),
                PlayerCount = platform.GetLobbyMemberCount(lobby),
                MaxPlayers = platform.GetLobbyMemberLimit(lobby),
                IsOpen = platform.GetLobbyData(lobby, KeyOpen) != "0",
                IsVisible = platform.GetLobbyData(lobby, KeyVisible) == "1",
                HasPassword = !string.IsNullOrEmpty(platform.GetLobbyData(lobby, KeyPassword)),
                SteamLobbyType = ReadType(platform, lobby),
                Metadata = ReadMetadata(platform, lobby, buffer),
            };
        }

        /// <summary>로비 데이터에서 룸 메타데이터를 읽습니다. 프로토콜 제한을 넘는 항목은 버립니다.</summary>
        public static Dictionary<string, string> ReadMetadata(ISteamPlatform platform, ulong lobby, List<KeyValuePair<string, string>> buffer = null)
        {
            buffer ??= new List<KeyValuePair<string, string>>();
            buffer.Clear();
            platform.GetLobbyData(lobby, buffer);
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            int total = 0;
            foreach (var pair in buffer)
            {
                if (metadata.Count >= ProtocolLimits.MaxMetadataEntries) break;
                if (!TryDecodeMetadataKey(pair.Key, out string key)) continue;
                string value = pair.Value ?? string.Empty;
                int valueBytes = Encoding.UTF8.GetByteCount(value);
                if (valueBytes > ProtocolLimits.MaxMetadataValueBytes) continue;
                total += Encoding.UTF8.GetByteCount(key) + valueBytes;
                if (total > ProtocolLimits.MaxMetadataTotalBytes) break;
                metadata[key] = value;
            }
            buffer.Clear();
            return metadata;
        }
    }

    /// <summary>호스트가 입장을 거부한 사유. 로비 데이터 <see cref="SteamLobbyData.KeyDenied"/>에 한 글자로 적습니다.</summary>
    public enum SteamDenyReason
    {
        /// <summary>비밀번호가 없거나 틀림.</summary>
        WrongPassword = 'w',

        /// <summary>비밀번호를 너무 많이 틀려서 잠시 잠김.</summary>
        PasswordLocked = 'l',

        /// <summary>친구 전용 룸인데 멤버 누구의 Steam 친구도 아님.</summary>
        NotFriend = 'f',

        /// <summary>비공개 룸인데 멤버 누구의 Steam 친구도 아님(초대는 친구에게만 갑니다).</summary>
        NotInvited = 'i',
    }

    /// <summary>입장 거부 기록 하나: 계정, 그 입장의 nonce, 사유.</summary>
    public readonly struct SteamDenial
    {
        public readonly ulong Id;
        public readonly string Nonce;
        public readonly SteamDenyReason Reason;

        public SteamDenial(ulong id, string nonce, SteamDenyReason reason)
        {
            Id = id;
            Nonce = nonce;
            Reason = reason;
        }
    }
}
