---
title: Server configuration, deployment, reverse proxy, and operations
doc_id: agents.server.ops
audience: ai-agent
layer: server
summary: Complete server settings reference (Auth, Rooms, Udp, RateLimits, Proxy), config precedence and env var naming, Docker and direct deployment, reverse proxy trust rules, startup failures, log messages, capacity, and the dev external-network test setup.
keywords: [server configuration, appsettings, environment variables, Docker, docker compose, deployment, reverse proxy, X-Forwarded-For, KnownProxies, KnownNetworks, rate limits, Udp PublicHost, startup failure, logs, capacity, external-test.sh, Playit, Cloudflare tunnel]
source_paths:
  - server/src/P2PNet.Server/appsettings.json
  - server/src/P2PNet.Server/appsettings.Development.json
  - server/src/P2PNet.Server/ServerComposition.cs
  - server/src/P2PNet.Server/Http/ProxySupport.cs
  - server/src/P2PNet.Server/Http/RateLimiting.cs
  - server/src/P2PNet.Server/Udp/UdpOptions.cs
  - server/src/P2PNet.Server/Rooms/RoomOptions.cs
  - server/src/P2PNet.Server/Auth/AuthOptions.cs
  - Dockerfile
  - docker-compose.yml
  - .env.example
  - scripts/external-test.sh
  - scripts/external_test.py
related: [agents.server.auth, agents.server.rooms, agents.server.udp, agents.dev.release]
canonical_human_docs: [docs/guide/11-server-operations.md, docs/architecture.md#26-reverse-proxy-httpproxysupportcs, README.md]
---

# Server configuration, deployment, reverse proxy, and operations

## Server process model

One ASP.NET Core process runs REST (lobby) and UDP (control, NAT coordination, relay). All state is in memory: run exactly **one** instance; restarting loses all rooms; horizontal scaling is not supported.

## Configuration precedence and naming

`appsettings.json` → `appsettings.{Environment}.json` → environment variables → command line. Environment variable names join sections with `__`; arrays use `__0`, `__1` (for example `Auth__AppKeys__0`, `RateLimits__Auth__PermitLimit`). Command line form: `--Udp:Port=19050`.

New settings follow the Options pattern: a class with `public const string SectionName`, registered in `AddP2PNetServer` via `services.Configure<T>(builder.Configuration.GetSection(T.SectionName))`, consumed through `IOptions<T>`.

## Auth settings

| Key | Default | Meaning |
|---|---|---|
| `Auth:AppKeys` | `[]` (Development: `dev-app-key`) | allowed app keys; must match client `NetworkConfig.AppKey` |
| `Auth:JwtSigningKey` | none | HS256 key, ≥32 UTF-8 bytes, required outside Development |
| `Auth:Issuer` | `p2pnet` | JWT issuer |
| `Auth:Audience` | `p2pnet-clients` | JWT audience |
| `Auth:TokenLifetimeMinutes` | 60 | access token lifetime |

## Rooms settings

| Key | Default | Meaning |
|---|---|---|
| `Rooms:TicketLifetimeSeconds` | 30 | join ticket validity |
| `Rooms:UnclaimedRoomTimeoutSeconds` | 60 | delete room if nobody joins via UDP |
| `Rooms:CleanupIntervalSeconds` | 5 | janitor interval |
| `Rooms:MaxRooms` | 10000 | server-wide room cap |
| `Rooms:MaxUnclaimedRoomsPerAccount` | 3 | per-account unclaimed room cap |
| `Rooms:MaxRoomsPerAccount` | 3 | per-account cap on rooms held at once (member, valid reservation, or created-but-unclaimed); applies to create and join |
| `Rooms:PasswordIterations` | 20000 | PBKDF2-SHA256 iterations |
| `Rooms:MaxPasswordFailures` | 5 | consecutive wrong room passwords (all accounts combined) before the room locks |
| `Rooms:PasswordLockoutSeconds` | 10 | first lockout; doubles on each further lockout, resets on a correct password |
| `Rooms:PasswordLockoutMaxSeconds` | 300 | lockout cap |

While locked, `/v1/rooms/join` skips PBKDF2 and returns 429 `rate_limited` with `Retry-After`. Existing members rejoining are exempt.

## Udp settings

| Key | Default | Meaning |
|---|---|---|
| `Udp:Port` | 9050 | UDP bind port; 0 = OS chooses (tests) |
| `Udp:PublicHost` | none | UDP host advertised in join tickets; empty → request `Host` header |
| `Udp:PublicPort` | 0 | advertised UDP port; 0 → bound port |
| `Udp:DisconnectTimeoutMs` | 5000 | unresponsive connection timeout; also host-crash detection time |
| `Udp:PollIntervalMs` | 5 | UDP event polling interval |
| `Udp:ControlMessagesPerSecond` | 30 | per-peer control message limit (burst 2×) |
| `Udp:RelayBytesPerSecondPerPeer` | 262144 | relay per-peer bytes/s (0 = unlimited) |
| `Udp:RelayPacketsPerSecondPerPeer` | 600 | relay per-peer packets/s |
| `Udp:RelayBytesPerSecondPerRoom` | 524288 | relay per-room bytes/s |

Behind NAT, load balancers, or container port mappings, `Udp__PublicHost` (and `Udp__PublicPort` if remapped) **must** be set to the externally reachable address, or clients time out in `WaitingForRoom`.

## RateLimits settings (`Http/RateLimiting.cs`)

| Key | Default | Applies to |
|---|---|---|
| `RateLimits:Auth:PermitLimit` / `WindowSeconds` | 10 / 10 | `/v1/auth/*`, per **IP**, policy `"auth"` |
| `RateLimits:Player:PermitLimit` / `WindowSeconds` | 30 / 10 | `/v1/me`, `/v1/rooms*`, per **account**, policy `"player"` |
| `RateLimits:RoomJoin:PermitLimit` / `WindowSeconds` | 20 / 60 | `/v1/rooms/join`, per **IP**, global limiter (in addition to `"player"`) |

Exceeding → `429 {"error":"rate_limited"}` with `Retry-After` (seconds).

## Proxy settings and trust rules (`Http/ProxySupport.cs`)

| Key | Default | Meaning |
|---|---|---|
| `Proxy:TrustForwardedHeaders` | false | apply `X-Forwarded-For/Proto/Host` from trusted proxies |
| `Proxy:KnownProxies` | `[]` | trusted proxy IPs; loopback trusted by default when enabled |
| `Proxy:KnownNetworks` | `[]` | trusted CIDRs, e.g. `172.16.0.0/12` (Docker bridge) |
| `Proxy:ForwardLimit` | 1 | how many `X-Forwarded-For` hops to process from the right |

- Only REST goes through the proxy. UDP 9050 must be exposed directly (punching and relay need real addresses).
- When enabled, `UseP2PNetProxySupport()` runs `UseForwardedHeaders` first in the pipeline (before authentication and the rate limiter), rewriting `RemoteIpAddress`, scheme, and `Host`. IP rate limits then use the real client IP.
- If `Udp:PublicHost` is empty, the ticket's UDP host becomes `X-Forwarded-Host`. Setting `Udp:PublicHost` explicitly is safer.
- Headers from untrusted addresses are ignored. There is intentionally no "trust all" option (spoofed headers would bypass rate limits). Do not add one.
- Invalid IP/CIDR → startup exception (silently ignoring would revert rate limiting to the proxy's IP).
- Proxies must append (`$proxy_add_x_forwarded_for`) or overwrite `X-Forwarded-For`, never pass the client's value through.
- Verified by `ProxyTests` and against a real Kestrel process; operation behind a real reverse proxy was verified in a real game project deployment.

Example `.env` and nginx:

```bash
Proxy__TrustForwardedHeaders=true
Proxy__KnownNetworks__0=172.16.0.0/12
Udp__PublicHost=play.example.com
```

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-Host $host;
}
```

## Other server settings

| Key | Default | Meaning |
|---|---|---|
| `Urls` | `http://0.0.0.0:8080` | REST bind address |
| `Logging:LogLevel:Default` | `Information` (`Microsoft.AspNetCore`: `Warning`) | log level |
| `ASPNETCORE_ENVIRONMENT` | Docker: `Production`; `dotnet run`: `Development` (launchSettings) | environment |

## Running the server

### Local development
```bash
dotnet run --project server/src/P2PNet.Server    # REST :8080, UDP :9050, Development
```
Development registers `dev-app-key` and uses an ephemeral signing key (tokens die on restart; clients re-login).

### Docker
```bash
cp .env.example .env    # fill Auth__JwtSigningKey, Auth__AppKeys__0, Udp__PublicHost
docker compose up --build -d
curl http://localhost:8080/healthz
```
- Build context = repo root; `Dockerfile` copies only server + Protocol sources (`.dockerignore` excludes Unity runtime/tests/samples except `Runtime/Protocol`).
- Build image `mcr.microsoft.com/dotnet/sdk:10.0`, runtime `mcr.microsoft.com/dotnet/aspnet:10.0`, non-root user, `Production`.
- Exposes `8080/tcp`, `9050/udp`; compose `restart: unless-stopped`. No `HEALTHCHECK`; monitor `GET /healthz` externally.
- `docker build` and running the container were verified in a real game project deployment.

### Direct publish
```bash
dotnet publish server/src/P2PNet.Server -c Release -o out
ASPNETCORE_ENVIRONMENT=Production Auth__JwtSigningKey=... Auth__AppKeys__0=... dotnet out/P2PNet.Server.dll
```

## Ports

| Port | Purpose | Exposure |
|---|---|---|
| 8080/tcp | lobby REST | put a TLS reverse proxy in front when public |
| 9050/udp | control, NAT coordination, relay | expose directly, no proxy |

## Startup failures

| Message | Cause |
|---|---|
| `Auth:JwtSigningKey is required outside Development` | no signing key in non-Development |
| `Auth:JwtSigningKey must be at least 32 bytes` | key too short (any environment) |
| `Proxy:KnownProxies has an invalid IP address` / `KnownNetworks has an invalid CIDR` | bad proxy config while `TrustForwardedHeaders` is on |
| `UDP bind failed on port 9050` | port in use |

## Production checklist

- `Auth__JwtSigningKey`: ≥32 random bytes (`openssl rand -base64 48`), from a secret store or uncommitted `.env`.
- `Auth__AppKeys__0`: same as game build's `NetworkConfig.AppKey`.
- `Udp__PublicHost`: externally reachable host.
- Open UDP 9050 in firewall/security groups.
- REST behind TLS; client `ServerUrl` = `https://...`; enable `Proxy__*` behind a proxy.
- Single instance only. Collect stdout logs.

## Server log messages (Information level)

| Message | Meaning |
|---|---|
| `UDP listening on port 9050` | started |
| `Room r_... (CODE) created by guest_...` | room created |
| `Room r_...: [Player:1] Name joined as host` | UDP join |
| `Room r_...: [Player:2] disconnected (Timeout)` | connection lost |
| `Room r_...: [Player:2] left` | graceful leave |
| `Room r_...: [Player:2] kicked by host` | kick |
| `Room r_...: [Player:1] replaced by a new connection of the same account` | same-account reconnect |
| `Room r_...: host migrated [Player:1] -> [Player:2] (epoch 2)` | host migration |
| `Room r_... (CODE) removed: empty` / `never claimed` | room deleted |
| warn `relay rate limit exceeded by [Player:n] (reliable traffic dropped)` | relay limit hit |
| warn `Auth:AppKeys is empty; guest authentication will reject every request.` | no app keys |

Per-request logs are not emitted; logins and REST joins are not logged. Debug level adds UDP socket errors.

## Capacity and limits

- Server CPU is dominated by relay forwarding; rooms on Direct links exchange only control messages.
- A relayed 8-player room at 30 Hz sends ~210 KB/s host upload through the server. Estimate bandwidth as relay rooms × per-room traffic.
- UDP payloads are not encrypted. Join tickets and punch tokens protect access, not content.

## Version compatibility

- Server and client must share `ProtocolInfo.Version` (currently 1) or UDP connect fails with `ProtocolMismatch`. `/healthz` reports `protocol`.
- Clients must run the same game build (prefab IDs, state layouts, RPC IDs, scenes). Changing the app key per game version prevents mixing.

## Dev external-network test (`scripts/external-test.sh`)

Purpose: connect external game clients to a local server without port forwarding. Combines a Cloudflare Quick Tunnel (REST over HTTPS) and a Playit UDP tunnel.

```bash
scripts/external-test.sh agent     # claim Playit agent (prints https://playit.gg/claim/...)
scripts/external-test.sh start     # start dev server + tunnels
scripts/external-test.sh status
scripts/external-test.sh stop
```

- Dev server: Development env, REST `127.0.0.1:18081`, UDP `19051` (separate from 8080/9050 and from Unity test ports 18080/19050). Uses `dev-app-key`.
- Playit dashboard: create a **UDP, 1 port** tunnel with Local Address `127.0.0.1:19051`, PROXY protocol **off** (LiteNetLib cannot parse it).
- The script reads the matching tunnel's public address and sets `Udp:PublicHost/PublicPort` to it; trusts forwarded headers from the loopback `cloudflared`.
- It prints `ServerUrl=https://...trycloudflare.com` after `GET /healthz` returns 200. URL changes each time the tunnel restarts.
- Clients: `NetworkConfig.ServerUrl` = printed HTTPS URL, `AppKey=dev-app-key`, **`ForceRelay=true` on host and guests** (the UDP proxy rewrites client addresses, so direct punching is not tested).
- Options: `agent/start --udp-port <port>`, `start --http-port <port>`, `start --tunnel-id <ID>` when multiple tunnels match.
- State, logs, claim keys, and tools live in `.external-test/` (excluded from git and Docker context). Do not share the keys.
- Playit on macOS must be built from source (v0.17.1, `cargo build --release --locked -p playit-cli`) or provided via `PATH`/`P2PNET_PLAYIT`.
- Runner tests: `python3 -m unittest discover -s scripts/tests -v`.

CLI verification:

```bash
dotnet run --project dotnet/P2PNet.Cli -- --server <ServerUrl> --profile external-host --force-relay create
dotnet run --project dotnet/P2PNet.Cli -- --server <ServerUrl> --profile external-guest --force-relay --bot join <CODE>
```
