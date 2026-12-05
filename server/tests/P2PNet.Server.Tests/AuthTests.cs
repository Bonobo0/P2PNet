using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using P2PNet.Server.Auth;

namespace P2PNet.Server.Tests;

public class AuthTests(TestServerFactory factory) : IClassFixture<TestServerFactory>
{
    private const string DeviceId = "device-0123456789abcdef";

    private static async Task<AuthResponse> GuestLogin(HttpClient client, string deviceId = DeviceId, string? name = "Tester")
    {
        var response = await client.PostAsJsonAsync("/v1/auth/guest", new { appKey = TestServerFactory.AppKey, deviceId, displayName = name });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    [Fact]
    public async Task Guest_ValidAppKey_IssuesTokenUsableForMe()
    {
        using var client = factory.CreateClient();
        var auth = await GuestLogin(client);
        Assert.Equal("Bearer", auth.TokenType);
        Assert.StartsWith("guest_", auth.AccountId);
        Assert.Equal("Tester", auth.DisplayName);
        Assert.InRange(auth.ExpiresIn, 3500, 3600);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var me = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = await me.Content.ReadFromJsonAsync<MeResponse>();
        Assert.Equal(auth.AccountId, body!.AccountId);
        Assert.Equal("Tester", body.DisplayName);
        Assert.Equal("guest", body.Provider);
    }

    [Fact]
    public async Task Guest_SameDevice_GetsSameAccount_DifferentDevice_Differs()
    {
        using var client = factory.CreateClient();
        var a = await GuestLogin(client);
        var b = await GuestLogin(client);
        var c = await GuestLogin(client, "another-device-0123456789");
        Assert.Equal(a.AccountId, b.AccountId);
        Assert.NotEqual(a.AccountId, c.AccountId);
    }

    [Fact]
    public async Task Guest_DefaultAndSanitizedDisplayName()
    {
        using var client = factory.CreateClient();
        var noName = await GuestLogin(client, name: null);
        Assert.StartsWith("Guest-", noName.DisplayName);
        var messy = await GuestLogin(client, name: "  bad\u0000name " + new string('x', 40));
        Assert.Equal(DisplayNames.MaxLength, messy.DisplayName.Length);
        Assert.StartsWith("badname", messy.DisplayName);
    }

    [Theory]
    [InlineData("wrong-key", DeviceId, HttpStatusCode.Unauthorized, "invalid_credentials")]
    [InlineData(null, DeviceId, HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData(TestServerFactory.AppKey, "short", HttpStatusCode.BadRequest, "invalid_request")]
    public async Task Guest_InvalidRequests_AreRejected(string? appKey, string deviceId, HttpStatusCode expected, string error)
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/v1/auth/guest", new { appKey, deviceId });
        Assert.Equal(expected, response.StatusCode);
        Assert.Contains($"\"error\":\"{error}\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownProvider_Returns404()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/v1/auth/steam", new { appKey = TestServerFactory.AppKey });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithoutOrWithBadToken_Returns401()
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/me")).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-jwt");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Me_TokenSignedWithOtherKey_Returns401()
    {
        var forged = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "p2pnet",
            Audience = "p2pnet-clients",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "guest_forged", ["name"] = "x" },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes("another-signing-key-0123456789abcdef-xyz")), SecurityAlgorithms.HmacSha256),
        });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Me_ExpiredToken_Returns401()
    {
        var expired = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "p2pnet",
            Audience = "p2pnet-clients",
            NotBefore = DateTime.UtcNow.AddHours(-2),
            IssuedAt = DateTime.UtcNow.AddHours(-2),
            Expires = DateTime.UtcNow.AddHours(-1),
            Claims = new Dictionary<string, object> { ["sub"] = "guest_old", ["name"] = "x" },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestServerFactory.SigningKey)), SecurityAlgorithms.HmacSha256),
        });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expired);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }
}

public class AuthRateLimitTests
{
    [Fact]
    public async Task Guest_TooManyRequests_Returns429WithRetryAfter()
    {
        await using var factory = new TestServerFactory("Development", new Dictionary<string, string?>
        {
            ["RateLimits:Auth:PermitLimit"] = "3",
            ["RateLimits:Auth:WindowSeconds"] = "60",
        });
        using var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (int i = 0; i < 5; i++)
        {
            var response = await client.PostAsJsonAsync("/v1/auth/guest",
                new { appKey = TestServerFactory.AppKey, deviceId = "device-0123456789abcdef" });
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.Contains("rate_limited", await response.Content.ReadAsStringAsync());
                Assert.True(response.Headers.RetryAfter is not null);
            }
        }
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
    }
}

public class AuthStartupTests
{
    [Fact]
    public void Production_WithoutSigningKey_FailsToStart()
    {
        using var factory = new TestServerFactory("Production", new Dictionary<string, string?> { ["Auth:JwtSigningKey"] = "" });
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("JwtSigningKey", ex.ToString());
    }

    [Fact]
    public void ShortSigningKey_FailsToStart()
    {
        using var factory = new TestServerFactory("Development", new Dictionary<string, string?> { ["Auth:JwtSigningKey"] = "too-short" });
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("at least 32 bytes", ex.ToString());
    }

    [Fact]
    public async Task Development_WithoutSigningKey_UsesEphemeralKey()
    {
        await using var factory = new TestServerFactory("Development", new Dictionary<string, string?> { ["Auth:JwtSigningKey"] = "" });
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/v1/auth/guest",
            new { appKey = TestServerFactory.AppKey, deviceId = "device-0123456789abcdef" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
