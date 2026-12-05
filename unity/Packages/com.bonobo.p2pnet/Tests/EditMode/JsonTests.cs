using System.Collections.Generic;
using NUnit.Framework;

namespace P2PNet.Tests
{
    /// <summary>Core JSON 파서가 Unity 런타임(Mono, 로케일 설정)에서도 같은 결과를 내는지 확인합니다.</summary>
    public class JsonTests
    {
        [Test]
        public void RoundTrip_OnUnityRuntime()
        {
            var value = new Dictionary<string, object>
            {
                ["name"] = "파티 \"룸\"",
                ["max"] = 8,
                ["ratio"] = 0.25,
                ["meta"] = new Dictionary<string, string> { ["mode"] = "race" },
            };
            string json = Json.Serialize(value);
            StringAssert.Contains("0.25", json); // 로케일과 무관하게 '.' 소수점
            var parsed = Json.ParseObject(json);
            Assert.AreEqual("파티 \"룸\"", parsed.GetString("name"));
            Assert.AreEqual(8, parsed.GetInt("max"));
            Assert.AreEqual(0.25, (double)parsed["ratio"]);
            Assert.AreEqual("race", parsed.GetStringMap("meta")["mode"]);
        }

        [Test]
        public void LobbyResponse_Parses()
        {
            var obj = Json.ParseObject("{\"room\":{\"roomId\":\"r_1\",\"code\":\"ABC234\",\"playerCount\":2,\"maxPlayers\":8,\"metadata\":{}},\"joinTicket\":\"t\",\"expiresIn\":30,\"udp\":{\"host\":\"127.0.0.1\",\"port\":9050}}");
            Assert.AreEqual("ABC234", obj.GetObject("room").GetString("code"));
            Assert.AreEqual(9050, obj.GetObject("udp").GetInt("port"));
        }
    }
}
