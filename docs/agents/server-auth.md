---
title: Server authentication (guest login, JWT, IAuthProvider)
doc_id: agents.server.auth
audience: ai-agent
layer: server
summary: How the server authenticates players: POST /v1/auth/{provider}, the guest provider, app keys, guest account ID derivation, JWT issuance/validation, signing key rules, and how to add an external auth provider.
keywords: [authentication, guest login, JWT, HS256, signing key, app key, IAuthProvider, AuthResult, AuthIdentity, external auth, Steam, Firebase, /v1/me, deviceId, accountId]
source_paths:
  - server/src/P2PNet.Server/Auth/IAuthProvider.cs
  - server/src/P2PNet.Server/Auth/GuestAuthProvider.cs
  - server/src/P2PNet.Server/Auth/AppKeyValidator.cs
  - server/src/P2PNet.Server/Auth/TokenService.cs
  - server/src/P2PNet.Server/Auth/AuthEndpoints.cs
  - server/src/P2PNet.Server/Auth/AuthOptions.cs
related: [agents.server.rooms, agents.server.ops, agents.client.lobby, agents.dev.recipes]
canonical_human_docs: [docs/architecture.md#22-authentication, docs/guide/11-server-operations.md#external-authentication, docs/protocol.md#7-rest-api]
---

# Server authentication (guest login, JWT, IAuthProvider)

## Authentication endpoints

| Method | Path | Auth | Rate limit policy | Purpose |
|---|---|---|---|---|
| POST | `/v1/auth/{provider}` | none | `RateLimiting.AuthPolicy` ("auth"), per IP | Exchange credentials for a P2PNet JWT |
| GET | `/v1/me` | JWT | `RateLimiting.PlayerPolicy` ("player"), per account | Return `{accountId, displayName, provider}` from the token |

Both are mapped in `Auth/AuthEndpoints.cs`. `{provider}` selects an `IAuthProvider` by its `Name` (lowercase). Unknown provider → 404 `unknown_provider`.

### Guest login request and response

```json
POST /v1/auth/guest
request  { "appKey": "dev-app-key", "deviceId": "<16-128 chars, random>", "displayName": "Alice" }
response { "accessToken": "...", "tokenType": "Bearer", "expiresIn": 3600, "accountId": "guest_...", "displayName": "Alice" }
```

| HTTP | error | Cause |
|---|---|---|
| 400 | `invalid_request` | missing/malformed fields (`AuthResult.Invalid`) |
| 401 | `invalid_credentials` | unknown app key or rejected credentials (`AuthResult.Rejected`) |
| 404 | `unknown_provider` | provider name not registered |
| 429 | `rate_limited` | too many requests; `Retry-After` header in seconds |

## Auth provider contract (`IAuthProvider`)

```csharp
public sealed record AuthRequest(string? AppKey, string? DeviceId, string? DisplayName, string? Token);
public sealed record AuthIdentity(string AccountId, string DisplayName, string Provider);
public sealed record AuthResult(AuthIdentity? Identity, string? Error, string? Message)
{
    public static AuthResult Success(AuthIdentity identity);
    public static AuthResult Invalid(string message);   // → 400 invalid_request
    public static AuthResult Rejected(string message);  // → 401 invalid_credentials
}
public interface IAuthProvider
{
    string Name { get; }   // used in URL: POST /v1/auth/{Name}
    Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken);
}
```

- Guest uses `AppKey + DeviceId (+ DisplayName)`. External providers use `AppKey + Token (+ DisplayName)`.
- `AccountId` must be stable per user within a provider and ≤128 bytes (`ProtocolLimits.MaxAccountIdBytes`). Prefix it per provider (`guest_`, `ext_`) to avoid collisions.

## Guest provider behavior (`GuestAuthProvider`)

- Validates `appKey` with `AppKeyValidator` against `Auth:AppKeys` using constant-time comparison.
- `deviceId` must be 16–128 characters (`MinDeviceIdLength`/`MaxDeviceIdLength`) with no control characters; otherwise `invalid_request` with message `deviceId must be 16-128 characters` or `deviceId contains control characters`.
- Account ID: `guest_` + HMAC-SHA256(signing key, `appKey:deviceId`). Same device + app key → same account. The device ID cannot be recovered from the token.
- Display name: sanitized by `DisplayNames.Sanitize` (trim, strip control chars, max 32 chars). Empty → server assigns `Guest-xxxx`.
- If `Auth:AppKeys` is empty the server starts but logs a warning and rejects every guest login.

## JWT issuance and validation (`TokenService`)

- HS256 JWT, lifetime `Auth:TokenLifetimeMinutes` (default 60).
- Claims: `sub` (account ID), `name` (display name), `idp` (provider name, `TokenService.ProviderClaim`).
- Issuer `Auth:Issuer` (default `p2pnet`), audience `Auth:Audience` (default `p2pnet-clients`).
- All protected endpoints validate the token with JwtBearer. Read the caller with `user.AccountId()`, `user.DisplayName()`, `user.Provider()` (extensions in `PlayerClaims`).
- Rotating the signing key invalidates all tokens; clients get 401 and re-login automatically (guest flow only).

## Signing key rules (`SigningKeyProvider`)

| Environment | `Auth:JwtSigningKey` missing | Key shorter than 32 UTF-8 bytes |
|---|---|---|
| Development | ephemeral random key per process + warning (restart invalidates tokens) | startup fails |
| Any other (Production) | startup fails: `Auth:JwtSigningKey is required outside Development` | startup fails: `Auth:JwtSigningKey must be at least 32 bytes` |

Generate with `openssl rand -base64 48`. Inject via environment variable `Auth__JwtSigningKey`; never commit it.

## App keys

- `Auth:AppKeys` is a list; env vars `Auth__AppKeys__0`, `Auth__AppKeys__1`, …
- Development default (`appsettings.Development.json`): `dev-app-key`. Production has no default.
- App keys identify the app; they are not secrets. Must match client `NetworkConfig.AppKey`.
- Rotating the app key per game version is the recommended way to stop old builds from mixing with new ones (layouts, RPC IDs, and prefab IDs are build-bound).

## Adding an external auth provider (server side)

```csharp
using P2PNet.Server.Auth;

public sealed class ExternalAuthProvider(AppKeyValidator appKeys, IExternalTokenVerifier verifier) : IAuthProvider
{
    public string Name => "external";   // POST /v1/auth/external

    public async Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken)
    {
        if (!appKeys.IsValid(request.AppKey)) return AuthResult.Rejected("unknown appKey");
        if (string.IsNullOrEmpty(request.Token)) return AuthResult.Invalid("token is required");
        var user = await verifier.VerifyAsync(request.Token, cancellationToken);
        if (user is null) return AuthResult.Rejected("invalid token");
        string name = DisplayNames.Sanitize(request.DisplayName) ?? DisplayNames.Sanitize(user.Value.Name) ?? "Player";
        return AuthResult.Success(new AuthIdentity("ext_" + user.Value.UserId, name, Name));
    }
}
```

Register in `Program.cs` after `builder.AddP2PNetServer()`:

```csharp
builder.Services.AddSingleton<IExternalTokenVerifier, MyTokenVerifier>();
builder.Services.AddSingleton<IAuthProvider, ExternalAuthProvider>();
```

- To disable guest login, remove the `GuestAuthProvider` registration in `ServerComposition.AddP2PNetServer`.
- Test like `AuthTests`: register the provider through `TestServerFactory.WithWebHostBuilder` and call the endpoint.

## Using an external provider from the client

`NetworkManager.CreateRoomAsync/JoinRoomAsync/QuickJoinAsync` always perform guest login, so external auth must bypass them:

1. POST the external token to `/v1/auth/external` yourself (UnityWebRequest etc.).
2. `runner.Lobby.SetSession(new AuthSession { AccessToken, AccountId, DisplayName, ExpiresAtUtc })`.
3. Request rooms through `runner.Lobby` (`CreateRoomAsync`, `JoinByCodeAsync`, `QuickJoinAsync`), receiving a `JoinTicketInfo`.
4. `await runner.StartAsync(ticket)` within 30 s.

Tokens set via `SetSession` are not refreshed automatically; replace them before `ExpiresAtUtc`. Guest sessions refresh automatically 1 minute before expiry or after a 401.
