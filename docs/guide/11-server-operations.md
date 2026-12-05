# 11. Server operations

[한국어](../ko/guide/11-server-operations.md)

The server is a single ASP.NET Core process. It runs REST (lobby) and UDP (control, NAT coordination, relay) together and keeps all state in memory.

## How to run it

### Development (local)

```bash
dotnet run --project server/src/P2PNet.Server    # REST http://0.0.0.0:8080, UDP 9050
```

- The environment is `Development` (`Properties/launchSettings.json`).
- The app key `dev-app-key` is registered (`appsettings.Development.json`), and a temporary JWT signing key is generated on every run. Existing tokens become invalid on restart (clients log in again automatically).
- Settings can be overridden on the command line: `dotnet run --project server/src/P2PNet.Server -- --urls http://127.0.0.1:18080 --Udp:Port=19050`

### Docker

```bash
cp .env.example .env         # fill in the values (checklist below)
docker compose up --build -d
curl http://localhost:8080/healthz
docker compose logs -f
```

- The build context is the repository root. The `Dockerfile` copies only the server and the shared protocol sources.
- Images: build `mcr.microsoft.com/dotnet/sdk:10.0`, runtime `mcr.microsoft.com/dotnet/aspnet:10.0`, non-root user, environment `Production`.
- Exposed ports: `8080/tcp`, `9050/udp`. Compose uses `restart: unless-stopped`.
- The image has no `HEALTHCHECK`. Check `GET /healthz` from external monitoring.

### Direct deployment

```bash
dotnet publish server/src/P2PNet.Server -c Release -o out
ASPNETCORE_ENVIRONMENT=Production Auth__JwtSigningKey=... Auth__AppKeys__0=... dotnet out/P2PNet.Server.dll
```

Running `dotnet out/P2PNet.Server.dll` from the repository root does not read `appsettings.Development.json`. Supply the values you need through environment variables.

## Ports and network

| Port | Purpose | Exposure |
|---|---|---|
| 8080/tcp | Lobby REST | Put a TLS reverse proxy in front when exposing it to the internet |
| 9050/udp | Control connection, NAT hole punching coordination, relay | Exposed directly, without a proxy |

- A client receives the UDP address (`udp.host`, `udp.port`) along with the join ticket. The default is the `Host` header of the REST request and the actual UDP port.
- Behind NAT, a load balancer or container port mapping, you **must** set `Udp__PublicHost` (and `Udp__PublicPort` if needed) to the external address. If it is wrong, clients cannot establish the UDP connection and the join ends in a timeout.
- Hole punching works by the client's UDP socket connecting to the host from the same port it used to connect to the server. There is no extra port to open on the server side.

## Server settings

Settings are overridden in the order `appsettings.json` → `appsettings.{Environment}.json` → environment variables → command line. Environment variable names join sections with `__`, and arrays are written as `__0`, `__1` (for example `Auth__AppKeys__0`).

### Auth

| Key | Default | Meaning |
|---|---|---|
| `Auth:AppKeys` | `[]` (Development: `dev-app-key`) | List of app keys allowed to log in as guests. Must match the client's `NetworkConfig.AppKey`. It is an app identifier, not a secret |
| `Auth:JwtSigningKey` | none | JWT HS256 signing key. At least 32 UTF-8 bytes. **Required outside Development** |
| `Auth:Issuer` | `p2pnet` | JWT issuer |
| `Auth:Audience` | `p2pnet-clients` | JWT audience |
| `Auth:TokenLifetimeMinutes` | 60 | Access token lifetime (minutes) |

- If the app key list is empty the server starts, but logs a warning and rejects every guest login.
- Changing the signing key invalidates every issued token. Clients get a 401 and log in again, so the game is not affected.

### Rooms

| Key | Default | Meaning |
|---|---|---|
| `Rooms:TicketLifetimeSeconds` | 30 | Join ticket validity. The ticket must be submitted over UDP within this time |
| `Rooms:UnclaimedRoomTimeoutSeconds` | 60 | Time until a created room nobody has entered over UDP is deleted |
| `Rooms:CleanupIntervalSeconds` | 5 | Interval for cleaning up expired tickets and empty rooms |
| `Rooms:MaxRooms` | 10000 | Limit on the number of rooms on the whole server |
| `Rooms:MaxUnclaimedRoomsPerAccount` | 3 | Limit on "rooms nobody has entered yet" created by one account |
| `Rooms:MaxRoomsPerAccount` | 3 | Limit on rooms one account can occupy at once (rooms it is a member of + valid join reservations + created rooms nobody has entered yet). Applies to both creating and joining |
| `Rooms:PasswordIterations` | 20000 | PBKDF2-SHA256 iteration count for room passwords |
| `Rooms:MaxPasswordFailures` | 5 | The room is locked after this many consecutive wrong room passwords (across all accounts) |
| `Rooms:PasswordLockoutSeconds` | 10 | First lockout duration. Doubles on each further lockout. Resets when a correct password is entered |
| `Rooms:PasswordLockoutMaxSeconds` | 300 | Upper limit of the lockout duration |

While locked, `/v1/rooms/join` does not check the password and returns `429 {"error":"rate_limited"}` with `Retry-After`. Rejoining by an account that is already a member is not subject to the lock.

### Udp

| Key | Default | Meaning |
|---|---|---|
| `Udp:Port` | 9050 | UDP port. 0 lets the OS choose (for tests) |
| `Udp:PublicHost` | none | The UDP host announced to clients. If empty, the `Host` header of the REST request |
| `Udp:PublicPort` | 0 | The UDP port announced to clients. 0 means the actual bound port |
| `Udp:DisconnectTimeoutMs` | 5000 | Time after which an unresponsive connection is dropped. It is also the host crash detection time |
| `Udp:PollIntervalMs` | 5 | UDP event processing interval |
| `Udp:ControlMessagesPerSecond` | 30 | Per-peer limit on processed control messages (burst 2x). Messages beyond it are dropped |
| `Udp:RelayBytesPerSecondPerPeer` | 262144 (256 KB/s) | Relay byte limit per peer. 0 means unlimited |
| `Udp:RelayPacketsPerSecondPerPeer` | 600 | Relay packet limit per peer. 0 means unlimited |
| `Udp:RelayBytesPerSecondPerRoom` | 524288 (512 KB/s) | Relay byte limit per room. 0 means unlimited |

The default relay limits are sized so that an 8-player room at 30 Hz fits even when the host sends every snapshot through the relay (about 210 KB/s).

### RateLimits

| Key | Default | Applies to |
|---|---|---|
| `RateLimits:Auth:PermitLimit` / `WindowSeconds` | 10 / 10 | Login (`/v1/auth/*`), **per IP** |
| `RateLimits:Player:PermitLimit` / `WindowSeconds` | 30 / 10 | `/v1/me`, `/v1/rooms*`, **per account** |
| `RateLimits:RoomJoin:PermitLimit` / `WindowSeconds` | 20 / 60 | `/v1/rooms/join`, **per IP** (applied together with the per-account limit) |

Beyond the limit the server returns `429 {"error":"rate_limited"}` and a `Retry-After` header (seconds). Behind a reverse proxy, the `Proxy` settings are needed for the per-IP limits to apply to the real client IP.

### Proxy

| Key | Default | Meaning |
|---|---|---|
| `Proxy:TrustForwardedHeaders` | false | Apply `X-Forwarded-For/Proto/Host` from trusted proxies |
| `Proxy:KnownProxies` | `[]` | Trusted proxy IPs. When enabled, loopback is trusted by default |
| `Proxy:KnownNetworks` | `[]` | Trusted network CIDRs (for example `172.16.0.0/12`) |
| `Proxy:ForwardLimit` | 1 | How many hops of `X-Forwarded-For` to process, counting from the end |

### Other settings

| Key | Default | Meaning |
|---|---|---|
| `Urls` | `http://0.0.0.0:8080` | REST bind address |
| `Logging:LogLevel:Default` | `Information` | Log level (`Microsoft.AspNetCore` is `Warning`) |
| `ASPNETCORE_ENVIRONMENT` | Docker: `Production` | Environment name |

## Startup failures

| Error message | Cause |
|---|---|
| `Auth:JwtSigningKey is required outside Development` | No signing key in Production (or any environment other than Development) |
| `Auth:JwtSigningKey must be at least 32 bytes` | The signing key is too short (every environment) |
| `Proxy:KnownProxies has an invalid IP address` / `KnownNetworks has an invalid CIDR` | Malformed proxy settings (when `TrustForwardedHeaders` is on) |
| `UDP bind failed on port 9050` | Another process is using the port |

## Operations checklist

- [ ] `Auth__JwtSigningKey`: a random value of at least 32 bytes (`openssl rand -base64 48`). Do not put it in the repository or the image; inject it from a secret store or `.env`. Do not commit `.env`.
- [ ] `Auth__AppKeys__0`: the same value as `NetworkConfig.AppKey` in the game build. Using a separate key per game version lets you cut off old builds.
- [ ] `Udp__PublicHost`: the external domain/IP clients can reach.
- [ ] Open UDP 9050 in the firewall and security groups.
- [ ] Put REST behind a TLS reverse proxy and change the client's `ServerUrl` to `https://`. Behind a proxy, turn on `Proxy__*`.
- [ ] Run only **one** server instance. Room state is in memory only, so it is not shared between instances. Every room is lost on restart.
- [ ] Collect logs (`docker compose logs` or stdout collection).

## Reverse proxy

Only REST (8080) goes through the proxy; UDP (9050) is exposed directly.

```bash
# .env
Proxy__TrustForwardedHeaders=true
Proxy__KnownNetworks__0=172.16.0.0/12      # the network the proxy is on (for example the same Docker network)
# Proxy__KnownProxies__0=10.0.0.5          # to trust a single proxy IP
Udp__PublicHost=play.example.com
```

- When enabled, `X-Forwarded-For` (client IP), `X-Forwarded-Proto` and `X-Forwarded-Host` of requests from trusted proxies are applied. This happens before authentication and rate limiting.
- Headers from addresses not on the list are ignored. There is no setting that trusts every address, because forged headers could then bypass the rate limit.
- The proxy must append to `X-Forwarded-For` (nginx `$proxy_add_x_forwarded_for`) or overwrite it with the client address.
- If requests pass through several proxies, raise `Proxy__ForwardLimit`.
- If `Udp__PublicHost` is empty, `X-Forwarded-Host` is used as the UDP host in join tickets. In production it is safer to set it explicitly.

nginx example:

```nginx
server {
    listen 443 ssl;
    server_name play.example.com;
    # ssl_certificate ...;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header X-Forwarded-Host $host;
    }
}
```

This configuration is an example. Operation behind a real reverse proxy was confirmed in the deployment of a real game project.

## Development external-network testing (Playit UDP + Cloudflare HTTPS)

A test path for connecting external game clients to a local server without port forwarding on the router. [Playit](https://playit.gg/download/macos) does not provide a macOS binary, so build the official source. [Cloudflare Quick Tunnel](https://developers.cloudflare.com/tunnel/get-started/quick-tunnels/) issues a temporary HTTPS address without an account or domain.

### Installation (macOS)

Run from the repository root. .NET SDK 10 and Python 3 are also required.

```bash
brew install rust cloudflared
mkdir -p .external-test/tools
git clone --depth 1 --branch v0.17.1 https://github.com/playit-cloud/playit-agent.git .external-test/tools/playit-agent
cd .external-test/tools/playit-agent
cargo build --release --locked -p playit-cli
cd ../../..
```

An already installed Playit executable can be specified as `playit`/`playit-cli` on `PATH` or with `P2PNET_PLAYIT=/absolute/path/playit`. This setup uses `--secret_path`, `--stdout` and `start` of the supported 0.17.1 CLI.

### Linking the account and running

```bash
scripts/external-test.sh agent
```

1. Link the agent to your account at the printed `https://playit.gg/claim/...`.
2. In the Playit dashboard create a **UDP, 1 port** tunnel and set the Local Address to **127.0.0.1:19051**. Leave PROXY protocol off (LiteNetLib does not handle that header).
3. Run `scripts/external-test.sh start`. It reads the public address of the active UDP tunnel whose local destination matches and starts the server.

```bash
scripts/external-test.sh start
scripts/external-test.sh status
scripts/external-test.sh stop
```

- The server runs separately in the Development environment on REST `127.0.0.1:18081` and UDP `19051`. It does not stop an existing 8080/9050 server or modify `appsettings.json`. It uses the server project's Development app key (`dev-app-key` by default).
- REST uses the printed `ServerUrl=https://...trycloudflare.com`. The script reports success after checking that `GET <ServerUrl>/healthz` returns 200. The HTTPS address changes when the tunnel is recreated.
- The server's `Udp:PublicHost/PublicPort` are set to the Playit public address, so the REST domain is never mistakenly used as the UDP address. Proxy header trust is turned on and requests are accepted from the Cloudflare process on loopback.
- In the Unity client, change `NetworkConfig.ServerUrl` to the printed HTTPS address and set `AppKey=dev-app-key` and **`ForceRelay=true`**. Test devices do not need Tailscale or Playit installed.
- In a Party Demo build, enter the same HTTPS REST address in the lobby's **Server** field and press **Refresh**. Do not put Playit's `...ply.gg:<UDP port>` in this field. The UDP address is received automatically from the REST join response. An already built game can also change the REST address through the Server field. If a request to a wrong address is in flight, retry after the request timeout (15 seconds by default) or restart the game.
- Turn `ForceRelay` on for both the host and guests. This setup verifies room joining and relayed game traffic through the proxy. To test direct P2P hole punching, UDP must be exposed directly on a public server.
- To change the port, change `agent/start --udp-port <port>` and the Local Address in Playit together. Change REST with `start --http-port <port>`. If several UDP tunnels match, choose with `start --tunnel-id <ID>`.
- State, logs, the account link key and build tools are stored in `.external-test/`. It is excluded from Git and the Docker context, and `stop` only terminates processes the script started. Do not share the key. If the Mac sleeps or the agent/server/HTTPS tunnel exits, connections drop too.

Checking a real connection with two CLIs:

```bash
dotnet run --project dotnet/P2PNet.Cli -- --server <ServerUrl> --profile external-host --force-relay create
# from another terminal/external device, join with the room code printed by the command above
dotnet run --project dotnet/P2PNet.Cli -- --server <ServerUrl> --profile external-guest --force-relay --bot join <CODE>
```

Check `[room] joined` on both peers, `Relay` in `/links`, and the replicated state in `/objects`. Verifying by connecting through the public address from the same Mac and verifying from a separate LTE/external Wi-Fi device are different things and should be told apart.

## REST API

The JSON formats of requests and responses are in [chapter 7 of the wire protocol](../protocol.md#7-rest-api). Field names are camelCase.

| Method | Path | Auth | Limit | Description |
|---|---|---|---|---|
| GET | `/healthz` | - | - | `{"status":"ok","protocol":1}` |
| POST | `/v1/auth/{provider}` | - | Per IP | Login. The default provider is `guest` |
| GET | `/v1/me` | JWT | Per account | Account information of the token |
| POST | `/v1/rooms` | JWT | Per account | Create a room → 201, room info + join ticket |
| GET | `/v1/rooms?offset=&limit=&meta=k:v` | JWT | Per account | Public room list (`meta` can be repeated) |
| POST | `/v1/rooms/join` | JWT | Per account | Join by code → join ticket |
| POST | `/v1/rooms/quick-join` | JWT | Per account | Quick join → join ticket |

- The error body is `{"error": "code", "message": "..."}`. The code list is in [chapter 3](03-lobby-and-rooms.md#error-handling).
- Authentication failure (no token, expired) is 401.

## Room rules and limits

| Item | Value |
|---|---|
| Room code | 6 characters, `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`. Input is case-insensitive, with spaces and `-` removed |
| Players | 2 to 8 (8 by default) |
| Room name, display name | Control characters removed, 32 characters |
| Password | 64 characters or less, stored with PBKDF2-SHA256 |
| Metadata | 16 entries, keys 64 bytes, values 256 bytes, 1024 bytes total |
| Join reservation | Holds a slot for 30 seconds from ticket issue (included in `playerCount` in the list) |
| Kick | That account cannot join again while the room is alive |
| Same account reconnecting | The earlier connection is dropped with `Replaced` and the new one is accepted as a new member (new `PlayerRef`) |
| Empty room | Deleted immediately when the last member leaves. A room nobody entered is deleted after 60 seconds |

## Logs

Messages logged at the default `Information` level. There is no per-request logging.

| Message | Meaning |
|---|---|
| `UDP listening on port 9050` | Startup complete |
| `Room r_... (CODE) created by guest_...` | Room created |
| `Room r_...: [Player:1] Name joined as host` | UDP join (the first member is the host) |
| `Room r_...: [Player:2] disconnected (Timeout)` | Connection lost |
| `Room r_...: [Player:2] left` | Normal leave |
| `Room r_...: [Player:2] kicked by host` | Kick |
| `Room r_...: [Player:1] replaced by a new connection of the same account` | Same account reconnected |
| `Room r_...: host migrated [Player:1] -> [Player:2] (epoch 2)` | Host change |
| `Room r_... (CODE) removed: empty` / `never claimed` | Room deleted |
| `relay rate limit exceeded by [Player:n] (reliable traffic dropped)` (warning) | Relay limit exceeded. Raise the limit or reduce traffic |
| `Auth:AppKeys is empty; guest authentication will reject every request.` (warning) | App keys not configured |

Logins and REST joins are not logged.

## Capacity and limitations

- The server does not run game logic, so CPU use is mostly relay forwarding. Rooms with direct links only exchange control messages.
- An 8-player room connected through the relay sends about 210 KB/s to the server, measured as host upload (30 Hz, about 1 KB of snapshot per client). Compute server bandwidth as the number of relayed rooms × traffic per room.
- State is in memory only, so horizontal scaling (several instances) is not supported.
- UDP payloads are not encrypted. Permission to join is protected by single-use tickets and punch tokens, but the contents of game data are not protected.

## External authentication

The default is guest login. To use external authentication such as Steam, a platform account or your own account server, implement `IAuthProvider` and register it. A registered provider is exposed as `POST /v1/auth/{Name}`, and when verification succeeds the server issues a P2PNet JWT.

### Server

```csharp
using P2PNet.Server.Auth;

// You implement the service that verifies external tokens yourself.
public interface IExternalTokenVerifier
{
    Task<(string UserId, string Name)?> VerifyAsync(string token, CancellationToken cancellationToken);
}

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

Register it in `Program.cs` after `builder.AddP2PNetServer()`.

```csharp
builder.Services.AddSingleton<IExternalTokenVerifier, MyTokenVerifier>();
builder.Services.AddSingleton<IAuthProvider, ExternalAuthProvider>();
```

- `AccountId` must be stable within the provider (the same user always gets the same value) and 128 bytes or less. Add a prefix per provider so they do not collide.
- `AuthResult.Invalid` becomes 400 `invalid_request` and `Rejected` becomes 401 `invalid_credentials`.
- To block guest login, remove the `GuestAuthProvider` registration from `ServerComposition.AddP2PNetServer`.

### Client (Unity)

```csharp
[Serializable]
private sealed class AuthResponse { public string accessToken; public int expiresIn; public string accountId; public string displayName; }

private async Task HostWithExternalLogin(NetworkManager runner, string externalToken)
{
    // 1) Exchange the external token for a P2PNet token
    string body = JsonUtility.ToJson(new ExternalAuthRequest { appKey = runner.Config.AppKey, token = externalToken });
    string json = await PostJson(runner.Config.ServerUrl + "/v1/auth/external", body);   // implement it yourself with UnityWebRequest or similar
    var auth = JsonUtility.FromJson<AuthResponse>(json);
    runner.Lobby.SetSession(new AuthSession
    {
        AccessToken = auth.accessToken,
        AccountId = auth.accountId,
        DisplayName = auth.displayName,
        ExpiresAtUtc = DateTime.UtcNow.AddSeconds(auth.expiresIn),
    });

    // 2) Room requests go through Lobby and the session starts with StartAsync (the NetworkManager room API would log in as a guest again)
    var ticket = await runner.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "My room" });
    await runner.StartAsync(ticket);
}

[Serializable]
private sealed class ExternalAuthRequest { public string appKey; public string token; public string displayName; }
```

A token set with `SetSession` is not refreshed automatically. Obtain a new one and set it before `ExpiresAtUtc`.

## Version compatibility

- If the protocol versions (`ProtocolInfo.Version`, currently 1) of the server and client differ, the UDP connection is rejected with `ProtocolMismatch`. You can check it with the `protocol` value of `/healthz`.
- Clients must all be **the same build**. Prefab IDs, state layout, RPC IDs and scene contents are all tied to the build. When you update the game, changing the app key so that it does not mix with earlier builds is the recommended approach.
