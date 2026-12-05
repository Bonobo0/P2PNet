namespace P2PNet.Core.Tests.Steam;

/// <summary>Steam 로비 데이터 인코딩: 룸 상태, 메타데이터 키, 입장 표시, 강퇴 목록, 룸 코드.</summary>
public sealed class SteamLobbyDataTests
{
    [Fact]
    public void RoomState_RoundTrips_AndFormatIsStable()
    {
        var state = SteamRoomState.Initial(76561198000000001UL, "0a1b2c3d");
        state.Members.Add(new SteamRoomMember { Player = new PlayerRef(state.NextPlayer++), Id = 76561198000000002UL, Nonce = "ffffffff" });
        state.Epoch = 3;
        state.Revision = 12;

        string text = state.Encode();
        // 형식이 바뀌면 이미 떠 있는 다른 버전의 피어와 맞지 않게 됩니다(docs/protocol.md 8장).
        Assert.Equal("3;12;76561198000000001;3;1:76561198000000001:1:0a1b2c3d,2:76561198000000002:0:ffffffff", text);

        Assert.True(SteamRoomState.TryParse(text, out var parsed));
        Assert.Equal(3u, parsed.Epoch);
        Assert.Equal(12u, parsed.Revision);
        Assert.Equal(76561198000000001UL, parsed.Host);
        Assert.Equal(3, parsed.NextPlayer);
        Assert.Equal(2, parsed.Members.Count);
        Assert.True(parsed.Members[0].Linked);
        Assert.False(parsed.Members[1].Linked);
        Assert.Equal(new PlayerRef(2), parsed.PlayerOf(76561198000000002UL));
        Assert.Equal("ffffffff", parsed.Members[1].Nonce);
        Assert.Equal(text, parsed.Encode());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("1;1;5;2")]                                   // 필드 부족
    [InlineData("0;1;5;2;1:5:1:aa")]                          // epoch 0
    [InlineData("1;1;0;2;1:5:1:aa")]                          // 호스트 0
    [InlineData("1;1;6;2;1:5:1:aa")]                          // 호스트가 멤버가 아님
    [InlineData("1;1;5;1;1:5:1:aa")]                          // 다음 PlayerRef가 이미 쓴 번호
    [InlineData("1;1;5;3;1:5:1:aa,1:6:0:bb")]                 // PlayerRef 중복
    [InlineData("1;1;5;3;1:5:1:aa,2:5:0:bb")]                 // SteamID 중복
    [InlineData("1;1;5;2;0:5:1:aa")]                          // PlayerRef 0
    [InlineData("1;1;5;70000;65536:5:1:aa")]                  // PlayerRef 범위 밖
    [InlineData("1;1;5;2;1:5:2:aa")]                          // linked가 0/1이 아님
    [InlineData("1;1;5;2;1:5:1:ZZ")]                          // nonce가 hex가 아님
    [InlineData("1;1;5;2;1:5:1:")]                            // nonce 없음
    [InlineData("-1;1;5;2;1:5:1:aa")]                         // 부호
    [InlineData("1;1;5;2;1:5:1:aa;extra")]                    // 필드 초과
    [InlineData("1;1;5;2; 1:5:1:aa")]                         // 공백
    public void RoomState_RejectsMalformedText(string? text)
    {
        Assert.False(SteamRoomState.TryParse(text, out var state));
        Assert.Null(state);
    }

    [Fact]
    public void RoomState_RejectsOversizedInput()
    {
        Assert.False(SteamRoomState.TryParse("1;1;5;2;1:5:1:" + new string('a', 5000), out _));
        // 멤버 수 상한
        var members = string.Join(",", Enumerable.Range(1, ProtocolLimits.MaxMembers + 1).Select(i => $"{i}:{i + 100}:0:aa"));
        Assert.False(SteamRoomState.TryParse($"1;1;101;{ProtocolLimits.MaxMembers + 2};{members}", out _));
    }

    [Theory]
    [InlineData("mode", "p2p.m.mode")]
    [InlineData("map_2-b", "p2p.m.map_2-b")]
    [InlineData("Mode", "p2p.m.%4dode")]              // 대문자는 이스케이프해서 소문자 키와 겹치지 않게 합니다.
    [InlineData("a.b c", "p2p.m.a%2eb%20c")]
    [InlineData("모드", "p2p.m.%eb%aa%a8%eb%93%9c")]
    public void MetadataKey_EncodesToLowercaseSafeKey_AndDecodes(string key, string encoded)
    {
        Assert.Equal(encoded, SteamLobbyData.EncodeMetadataKey(key));
        Assert.True(SteamLobbyData.TryDecodeMetadataKey(encoded, out string decoded));
        Assert.Equal(key, decoded);
        // Steam이 키의 대소문자를 바꿔도 같은 키로 풀립니다.
        Assert.True(SteamLobbyData.TryDecodeMetadataKey(encoded.ToUpperInvariant(), out decoded));
        Assert.Equal(key, decoded);
    }

    [Theory]
    [InlineData("p2p.state")]
    [InlineData("p2p.m.")]
    [InlineData("p2p.m.%")]
    [InlineData("p2p.m.%4")]
    [InlineData("p2p.m.%zz")]
    [InlineData("p2p.m.a b")]
    [InlineData("p2p.m.%ff%fe")]      // 잘못된 UTF-8
    [InlineData("other.key")]
    public void MetadataKey_RejectsForeignOrMalformedKeys(string key) =>
        Assert.False(SteamLobbyData.TryDecodeMetadataKey(key, out _));

    [Fact]
    public void MetadataKey_LongestKeyFitsSteamKeyLimit()
    {
        // 키 64바이트가 모두 이스케이프돼도 Steam 키 제한(255) 안에 들어갑니다.
        string key = new('가', 21); // 63바이트
        string encoded = SteamLobbyData.EncodeMetadataKey(key);
        Assert.True(encoded.Length <= 255);
        Assert.True(SteamLobbyData.TryDecodeMetadataKey(encoded, out string decoded));
        Assert.Equal(key, decoded);
    }

    [Fact]
    public void Join_FormatsAndParsesVersionAndNonce()
    {
        string nonce = SteamLobbyData.NewNonce();
        Assert.Equal(8, nonce.Length);
        Assert.NotEqual(nonce, SteamLobbyData.NewNonce());
        string join = SteamLobbyData.FormatJoin(nonce);
        Assert.True(SteamLobbyData.TryParseJoin(join, out int version, out string parsed));
        Assert.Equal(ProtocolInfo.Version, version);
        Assert.Equal(nonce, parsed);

        foreach (string bad in new[] { null!, "", "1", "1.", ".abcd", "x.abcd", "1.ABCD", "1.zz", "1.abcd.ef", new string('1', 40) + ".ab" })
            Assert.False(SteamLobbyData.TryParseJoin(bad, out _, out _), bad);
    }

    [Fact]
    public void Bans_RoundTrip_SkipInvalidEntries_AndKeepNewest()
    {
        var parsed = new List<ulong>();
        SteamLobbyData.ParseBans("5,6,x,,0,6,-1,7", parsed);
        Assert.Equal([5UL, 6UL, 7UL], parsed);
        Assert.Equal("5,6,7", SteamLobbyData.FormatBans(parsed));

        var many = Enumerable.Range(1, SteamLobbyData.MaxBans + 10).Select(i => (ulong)i).ToList();
        SteamLobbyData.ParseBans(SteamLobbyData.FormatBans(many), parsed);
        Assert.Equal(SteamLobbyData.MaxBans, parsed.Count);
        Assert.Equal(11UL, parsed[0]); // 오래된 항목부터 밀려납니다.
        Assert.Equal((ulong)(SteamLobbyData.MaxBans + 10), parsed[^1]);
    }

    [Fact]
    public void Code_GeneratesFromAlphabet_AndNormalizesInput()
    {
        string code = SteamLobbyData.NewCode();
        Assert.Equal(SteamLobbyData.CodeLength, code.Length);
        Assert.All(code, c => Assert.Contains(c, SteamLobbyData.CodeAlphabet));

        Assert.Equal("ABC234", SteamLobbyData.NormalizeCode(" abc-234 "));
        Assert.Null(SteamLobbyData.NormalizeCode("ABC23"));     // 짧음
        Assert.Null(SteamLobbyData.NormalizeCode("ABC2345"));   // 김
        Assert.Null(SteamLobbyData.NormalizeCode("ABC10O"));    // 알파벳에 없는 0, 1, O
        Assert.Null(SteamLobbyData.NormalizeCode(null));
    }

    [Fact]
    public void Name_IsTrimmedStrippedAndCut()
    {
        Assert.Equal("Party", SteamLobbyData.SanitizeName("  Par\u0001ty\n "));
        Assert.Null(SteamLobbyData.SanitizeName(" \t "));
        Assert.Null(SteamLobbyData.SanitizeName(null));
        Assert.Equal(SteamLobbyData.MaxRoomNameLength, SteamLobbyData.SanitizeName(new string('x', 100))!.Length);
    }
}
