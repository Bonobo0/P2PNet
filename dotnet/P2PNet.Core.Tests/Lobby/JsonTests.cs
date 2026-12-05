namespace P2PNet.Core.Tests.Lobby;

public class JsonTests
{
    [Fact]
    public void Parse_AllValueKinds()
    {
        var obj = Json.ParseObject("""
            { "s": "a\"b\\c\u00e9\n", "i": -42, "big": 12345678901, "d": 1.5e3, "t": true, "f": false, "n": null,
              "arr": [1, "x", [], {}], "obj": { "k": "v" } }
            """);
        Assert.Equal("a\"b\\cé\n", obj.GetString("s"));
        Assert.Equal(-42, obj.GetInt("i"));
        Assert.Equal(12345678901L, obj.GetLong("big"));
        Assert.Equal(1500L, obj.GetLong("d"));
        Assert.True(obj.GetBool("t"));
        Assert.False(obj.GetBool("f", true));
        Assert.Null(obj["n"]);
        Assert.Equal(4, obj.GetArray("arr").Count);
        Assert.Equal("v", obj.GetStringMap("obj")["k"]);
        Assert.Null(obj.GetString("missing"));
        Assert.Equal(7, obj.GetInt("missing", 7));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"a\":}")]
    [InlineData("[1,]")]
    [InlineData("{\"a\":1} x")]
    [InlineData("\"unterminated")]
    [InlineData("{'a':1}")]
    [InlineData("tru")]
    [InlineData("\"bad \\q escape\"")]
    public void Parse_Invalid_Throws(string input)
    {
        Assert.Throws<JsonParseException>(() => Json.Parse(input));
    }

    [Fact]
    public void Parse_DeepNesting_Throws()
    {
        string deep = new string('[', 100) + new string(']', 100);
        Assert.Throws<JsonParseException>(() => Json.Parse(deep));
    }

    [Fact]
    public void Serialize_RoundTrips()
    {
        var value = new Dictionary<string, object>
        {
            ["name"] = "파티 \"룸\"\t",
            ["max"] = 8,
            ["ratio"] = 0.25,
            ["open"] = true,
            ["none"] = null,
            ["meta"] = new Dictionary<string, string> { ["mode"] = "race" },
            ["list"] = new List<object> { 1L, "two" },
        };
        string json = Json.Serialize(value);
        var parsed = Json.ParseObject(json);
        Assert.Equal("파티 \"룸\"\t", parsed.GetString("name"));
        Assert.Equal(8, parsed.GetInt("max"));
        Assert.Equal(0.25, (double)parsed["ratio"]);
        Assert.True(parsed.GetBool("open"));
        Assert.Null(parsed["none"]);
        Assert.Equal("race", parsed.GetStringMap("meta")["mode"]);
        Assert.Equal("two", parsed.GetArray("list")[1]);
    }

    [Fact]
    public void Serialize_ControlCharsEscaped()
    {
        Assert.Equal("\"\\u0001\"", Json.Serialize("\u0001"));
    }
}
