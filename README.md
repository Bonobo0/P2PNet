# P2PNet

*Self-hosted P2P multiplayer for Unity party games, built to be AI coding agent-friendly.*

[한국어](README.ko.md)

A host-authoritative P2P multiplayer stack for Unity 6 party games (up to 8 players per room).

- **Server (C#, Docker)**: guest login (JWT), room creation / join by code / quick join / public room list, NAT hole punching coordination, UDP relay, host migration coordination.
- **Unity package `com.bonobo.p2pnet`**: a tick-based `[Networked]`/`[Rpc]` API.
  - `NetworkManager`: lobby, session, spawning, scene changes.
  - `NetworkObject` / `NetworkBehaviour`: `[Networked]` and `[Rpc]` source generator.
  - `NetworkTransform`, `NetworkRigidbody`, `NetworkAnimator`, `NetworkParticleSystem`.
  - `NetworkTextChat`, `NetworkVoiceChat`: room text chat (whispers, rate limits) and voice chat (push-to-talk, voice activity, 3D voice that follows each speaker's avatar and fades with distance).
- **Connectivity**: peers connect directly to the host when possible (hole punching) and fall back to the server relay automatically when they cannot.
- **Game loop**: tick-based (30 Hz by default). Snapshot interpolation or client prediction with reconciliation can be chosen per object, and when the host leaves another player takes over as host.

## What sets it apart

- **Everything is in one repository.** Login, lobby, NAT hole punching, relay, host migration and client prediction: the source of both the server and the Unity package is open, and you host the server yourself, so you control all of it. There is no external lobby or relay service and no per-concurrent-user billing.
- **The server does not simulate the game.** It only handles the lobby, hole punching coordination and relay. When a direct connection succeeds, game traffic does not pass through the server, so operating costs stay small.
- **Host migration is automatic.** When the host leaves, the room, the room code, `PlayerRef` values and `[Networked]` state are kept and another player takes over.
- **Steam mode goes beyond swapping the transport.** One setting switches to Steam lobbies and Steam Datagram Relay with no server, and lobby creation / listing / join by code / quick join, invites, kicks and host succession all work through the same API as server mode. Game code stays the same.
- **Core does not depend on UnityEngine.** Connection, tick, snapshot, prediction and migration logic is verified without Unity, using `dotnet test` and headless CLI bots. Steam logic is tested against an in-memory fake Steam.
- **Attribute-based API with readable generated code.** You write game logic with `[Networked]`, `[Rpc]` and `FixedUpdateNetwork`, and a Roslyn source generator emits plain C# source instead of IL weaving, so you can debug it.
- **Easy for AI coding agents to work with.** There is an [AGENTS.md](AGENTS.md) with the repository rules and [agent-oriented documentation](docs/agents/README.md) split by functional responsibility. Most logic can be verified with `dotnet test` and the headless CLI without the Unity editor, so an agent can check its own changes.
- **The scope is deliberately narrow.** It is built only for party games with 2 to 8 players per room. Large rooms, dedicated game servers and host cheat prevention are not goals.

## Documentation

The full list is in [docs/README.md](docs/README.md).

| Document | Audience |
|---|---|
| [User guide](docs/guide/01-getting-started.md) | Unity developers adding P2PNet to a game. From getting started through objects, RPCs, prediction, scenes, migration and configuration |
| [Server operations](docs/guide/11-server-operations.md) | People who deploy and operate the server |
| [Troubleshooting](docs/guide/12-troubleshooting.md) | Causes and fixes by symptom |
| [Developer guide](docs/dev/01-setup.md) | Developers changing P2PNet itself. Build, code structure, tests, extension procedures |
| [Architecture](docs/architecture.md), [Wire protocol](docs/protocol.md) | Design and packet formats |
| [AGENTS.md](AGENTS.md) | Code rules |
| [AI agent documentation](docs/agents/README.md) | Documentation for AI coding agents and RAG, split by functional responsibility |

## Running the server

### Local (development)

```bash
dotnet run --project server/src/P2PNet.Server     # REST http://localhost:8080, UDP 9050
```

In the Development environment the app key is `dev-app-key`, and a temporary JWT signing key is generated per process.

### Docker

```bash
cp .env.example .env        # fill in Auth__JwtSigningKey, Auth__AppKeys__0, Udp__PublicHost
docker compose up --build -d
curl http://localhost:8080/healthz
```

| Port | Purpose |
|---|---|
| 8080/tcp | Lobby REST. Put a TLS reverse proxy in front of it when exposing it to the internet. |
| 9050/udp | Control connection, relay, NAT coordination. Must be exposed directly, without a proxy. |

Environment variable names are appsettings sections joined with `__` (`Auth__JwtSigningKey`, `Udp__PublicHost`, `RateLimits__Auth__PermitLimit`, ...).

- `Auth__JwtSigningKey`: required. It must be at least 32 bytes; without it the server does not start in Production. Example: `openssl rand -base64 48`
- `Auth__AppKeys__N`: app keys allowed to log in as guests. Must match the client's `NetworkConfig.AppKey`. It is an app identifier, not a secret.
- `Udp__PublicHost` / `Udp__PublicPort`: the external UDP address announced to clients. Always set it behind a load balancer or NAT.
- Server state lives only in memory (rooms are lost on restart). The server is designed to run as a single instance.

### Running behind a reverse proxy

To test real game connections from external devices without port forwarding, use the [Playit UDP + Cloudflare HTTPS test setup](docs/guide/11-server-operations.md#development-external-network-testing-playit-udp--cloudflare-https). `scripts/external-test.sh` starts and stops a separate development server and the tunnels.

Only REST (8080) goes through the proxy (nginx, Caddy, a load balancer); UDP (9050) is exposed directly. Behind a proxy, turn on the `Proxy` settings so that per-IP rate limits apply to the real client IP.

```bash
# .env
Proxy__TrustForwardedHeaders=true
Proxy__KnownNetworks__0=172.16.0.0/12
Udp__PublicHost=play.example.com
```

- `KnownNetworks` is the CIDR of the network the proxy is on (for example the same Docker network). To trust a single proxy IP, use `Proxy__KnownProxies__0=10.0.0.5`.
- If `Udp__PublicHost` is left empty, `X-Forwarded-Host` is used as the UDP address in join tickets.
- When enabled, `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` from trusted proxies are applied. Loopback is trusted by default.
- Headers sent by addresses not on the list are ignored (forged headers cannot bypass the rate limit). There is no setting that trusts every address.
- If requests pass through several proxies, raise `Proxy__ForwardLimit` (default 1).
- The server does not start if an IP or CIDR is malformed.
- The proxy must append to `X-Forwarded-For` (`$proxy_add_x_forwarded_for`) or overwrite it with the client address. It must not pass the client-supplied value through unchanged.

## Installing the Unity package

Add LiteNetLib (OpenUPM) and the package to `Packages/manifest.json`.

```json
{
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.revenantx.litenetlib"] }
  ],
  "dependencies": {
    "com.revenantx.litenetlib": "2.1.4",
    "com.bonobo.p2pnet": "https://github.com/Bonobo0/P2PNet.git?path=/unity/Packages/com.bonobo.p2pnet"
  }
}
```

For local development you can also reference it as `"file:/absolute/path/unity/Packages/com.bonobo.p2pnet"`.

1. Run the menu **P2PNet → Create Config Assets**. It creates `Assets/P2PNet/Resources/NetworkConfig.asset` (loaded automatically) and the prefab table. Enter the server address and app key in the config.
2. Prefabs with a `NetworkObject` on the root are registered in the prefab table automatically (menu **P2PNet → Rebake Prefab Tables**).
3. Sample: Package Manager → P2PNet → Samples → import **Party Demo**. Add a single `PartyDemoBootstrap` to an empty scene and press Play to get an IMGUI lobby. Keep the server running with `dotnet run`.
4. To test on one PC you can launch the same build several times. From the second instance on, a different guest account is used automatically. The editor and a build also use different accounts.

### Minimal example

```csharp
using P2PNet;
using UnityEngine;

// When placed on the same GameObject as NetworkManager, callbacks are registered automatically.
public class Game : NetworkCallbacks
{
    public NetworkObject PlayerPrefab;

    public async void Host() => await GetComponent<NetworkManager>().CreateRoomAsync();          // room code: runner.Room.Code
    public async void Join(string code) => await GetComponent<NetworkManager>().JoinRoomAsync(code);

    public override void OnPlayerJoined(NetworkManager runner, PlayerRef player)
    {
        if (runner.IsHost) runner.Spawn(PlayerPrefab, Vector3.up, Quaternion.identity, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
    }

    // In a project with only the new Input System enabled, read from Keyboard.current (see the PartyDemoGame sample).
    public override void OnInput(NetworkManager runner, NetworkInputSink input) =>
        input.Set(new MoveInput { X = (sbyte)(Input.GetAxisRaw("Horizontal") * 127) });
}

public struct MoveInput : INetworkInput
{
    public sbyte X;
    public void Write(BitWriter w) => w.WriteByte((byte)X);
    public void Read(BitReader r) => X = (sbyte)r.ReadByte();
}

// Prefab: NetworkObject + NetworkTransform + Player
public partial class Player : NetworkBehaviour
{
    [Networked] private int _score;                     // → a Score property and serialization code are generated

    public override void FixedUpdateNetwork()           // runs every tick on the host (authority) and on your own character (prediction)
    {
        if (GetInput(out MoveInput input)) transform.position += Vector3.right * (input.X / 127f) * 5f * Runner.DeltaTime;
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.All)]
    private void Cheer(RpcInfo info) { /* runs on every peer */ }   // call: RpcCheer()
}
```

## Steam mode

P2PNet can run without the P2PNet server, using Steam lobbies (room creation, invites, joining) and Steam Datagram Relay (game data). Set `NetworkConfig.Mode` to `Steam` and copy the Facepunch.Steamworks DLLs into the project. The room API and game code stay the same, including room passwords; Steam mode adds friends-only and private rooms and a list of friends' rooms. The integration steps and limitations are in the [Steam mode guide](docs/guide/13-steam.md).

## Development

```bash
dotnet build P2PNet.sln
dotnet test P2PNet.sln                       # server, Core (integration tests over real sockets), source generator
scripts/unity-test.sh All --with-server      # EditMode + PlayMode in a running Unity editor (starts a test server automatically)
dotnet run --project dotnet/P2PNet.Cli -- --help   # headless client (demo, bots)
```

## Known limitations

- Hole punching has been confirmed to produce direct connections in real NAT environments. Behind NATs where hole punching fails (symmetric NAT and the like), the connection falls back to the relay.
- There are no plans to support mobile (iOS/Android). WebGL is not supported (browsers cannot open UDP sockets).
- PhysX is not deterministic across peers. Predicted physics is expected to be corrected by the host state.

## Remaining work

Still to verify:

- [ ] Invite overlay with a release Steam App ID (the overlay does not appear with the test App ID)
- [ ] The Facepunch.Steamworks adapter against real Steam, and Steam passwords / friends-only / private rooms with real accounts
- [ ] Voice chat microphone capture and playback in a real editor and builds

Needed for operations:

- [ ] CI (run `dotnet test` and the Unity EditMode/PlayMode tests automatically)
- [ ] Multi-instance server support (currently a single instance, no horizontal scaling)
- [ ] Room state persistence or restart recovery (state is in memory only, so every room is lost on restart)
- [ ] Encryption of UDP game traffic

Features:

- [ ] Joining friends-only/private lobbies by room code in Steam mode
- [ ] Editor debug window (connection state, prediction error, RPC statistics)
- [ ] Echo cancellation and noise suppression for voice chat

## License

[Apache License 2.0](LICENSE). The copyright notice is in [NOTICE](NOTICE). The Unity package folder contains copies of both files (`LICENSE.md`, `NOTICE.md`).
