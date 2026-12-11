# 10. Configuration reference

[한국어](../ko/guide/10-configuration.md)

## How the config is found

`NetworkManager` looks for its configuration (`NetworkConfig`) in `Awake` in this order.

1. The asset assigned to the `Config` field in the inspector
2. `Resources/NetworkConfig` (where the menu **P2PNet → Create Config Assets** creates it)
3. If neither exists, a temporary config with default values

- The asset can also be created with **Create → P2PNet → Network Config**.
- To use different servers per build, create several assets and choose with the `Config` field, or change it from code before the session (see [Changing it at runtime](#changing-it-at-runtime) below).

## Mode

| Field | Default | Meaning |
|---|---|---|
| `Mode` | `Server` | `Server`: the P2PNet server (REST lobby, hole punching/relay). `Steam`: Steam lobbies and Steam Datagram Relay, no server needed |

The Steam-mode-only fields (`SteamAppId`, `SteamLobbyDistance`, `SteamAutoJoinInvites`, `SteamChannel`, `SteamHostTimeoutSeconds`) and the fields not used in Steam mode are in [chapter 13](13-steam.md#configuration-fields).

## Server

| Field | Default | Meaning |
|---|---|---|
| `ServerUrl` | `http://127.0.0.1:8080` | Server REST address. `https://...` in production |
| `AppKey` | `dev-app-key` | An app key registered in the server's `Auth:AppKeys`. It is an app identifier, not a secret. In Steam mode it is used as the room search namespace |
| `HttpBackend` | `Auto` | The HTTP implementation used for the lobby REST |
| `RequestTimeoutSeconds` | 15 | Timeout of a single REST request |
| `ConnectTimeoutSeconds` | 20 | Timeout of the whole room join (UDP connection, link, handshake) |

`HttpBackend`:

| Value | Behaviour |
|---|---|
| `Auto` | UnityWebRequest for `https://`, HttpClient for `http://` (except non-loopback addresses in release builds, see below) |
| `UnityWebRequest` | Always UnityWebRequest. `http://` only works with **Allow downloads over HTTP** enabled in Player Settings |
| `HttpClient` | .NET HttpClient (except non-loopback `http://` addresses in release builds, see below) |

Unity 6's default settings block plain HTTP through UnityWebRequest. That is why `Auto` picks HttpClient for a development server (`http://`).

However, in a release build that is neither the editor nor a Development Build, if `ServerUrl` is an `http://` address that is not loopback (`127.0.0.1`, `localhost`, `::1`), `Auto` and `HttpClient` do not use HttpClient, because the guest device ID and token would go out in plain text. In that case an error is logged (`plain http:// to a non-loopback host`) and UnityWebRequest is used, which follows **Allow downloads over HTTP** in Player Settings (blocked by default). Use `https://` for production builds.

## Player

| Field | Default | Meaning |
|---|---|---|
| `DefaultDisplayName` | empty | Default display name. If empty the server assigns `Guest-xxxx`. `runner.DisplayName` takes precedence |

## Session

| Field | Default | Range | Meaning |
|---|---|---|---|
| `TickRate` | 30 | 1 to 120 | Simulation tick rate (Hz). **The host's value** applies |
| `SendRate` | 30 | 1 to TickRate | Snapshot send rate (Hz). **The host's value** applies. If it is not a divisor of TickRate, snapshots are sent at the nearest tick interval |
| `InputMarginTicks` | 2 | 0 to 30 | Ticks of margin kept for client input to arrive at the host. Raise it when jitter is high |
| `MaxResimulationTicks` | 32 | 1 to 60 | Maximum number of ticks re-run in prediction reconciliation. Beyond that the state is set without a rollback |
| `MigrationTimeoutSeconds` | 10 | 1 or more | How long to wait to re-establish the session with the new host after a host change |

- Clients follow the host's `TickRate`/`SendRate`. When the host changes, the new host keeps using the previous host's values.
- The other fields are each peer's own values.

## Links

| Field | Default | Meaning |
|---|---|---|
| `ForceRelay` | false | Skip hole punching and always use the server relay. Use it to test the relay path |
| `PunchTimeoutMs` | 3000 | How long to wait for hole punching. Beyond that, fall back to the relay |
| `DisconnectTimeoutMs` | 5000 | Time after which a UDP connection (server, direct link) is considered lost |
| `LocalPort` | 0 | Local UDP port. 0 lets the OS choose. Use it only when firewall rules require a fixed port |

## Simulation

| Field | Default | Meaning |
|---|---|---|
| `SimulatePhysics` | true | Switches `Physics.simulationMode` to `Script` during the session and calls `Physics.Simulate` every tick ([chapter 7](07-components.md#physics-simulation)) |
| `RunInBackground` | true | Turns on `Application.runInBackground` so the network loop does not stop when the window loses focus |

With `RunInBackground` off, a host that goes to the background stops, and the game stops for the other players too. Keep it on.

## Prefabs

| Field | Default | Meaning |
|---|---|---|
| `PrefabTable` | none | The prefab table added to `runner.Prefabs` when a session starts ([chapter 4](04-network-objects.md#registering-prefabs)) |

## Debug

| Field | Default | Meaning |
|---|---|---|
| `SimulatedLatencyMs` | 0 | Receive delay for game data (ms). Set on both sides, the RTT roughly doubles |
| `SimulatedJitterMs` | 0 | Extra jitter (0 to ms). Applied to unreliable packets only |
| `SimulatedLossPercent` | 0 | Loss rate (%, 0 to 50). Applied to unreliable packets only |
| `LogLevel` | `Info` | P2PNet log level (`Debug`, `Info`, `Warning`, `Error`). Logs appear in the Unity console with the `[P2PNet]` prefix |

- Network condition simulation applies only to direct/relay game data. It does not apply to the server control connection.
- Reliable messages are only delayed; they stay ordered and are never dropped.
- Playing during development with roughly `SimulatedLatencyMs = 75`, `SimulatedJitterMs = 10`, `SimulatedLossPercent = 2` shows in advance what prediction reconciliation and interpolation look like on the real internet. **Leave them at 0 in shipped builds.**

## NetworkManager inspector

| Field | Default | Meaning |
|---|---|---|
| Config | none | The config asset to use. If empty it is looked up in Resources |
| Dont Destroy On Load | true | Keeps the NetworkManager across scene changes (only when it is a root object) |

`NetworkManager.Instance` points to the first NetworkManager created. A scene can contain several (for tests), but use only one in a game.

## Changing it at runtime

```csharp
// Can only be changed before the session starts. Use a copy so the asset itself is not modified.
var config = Instantiate(runner.Config);
config.ServerUrl = "https://p2pnet.example.com";
config.SimulatedLatencyMs = 100;
runner.Config = config;
```

- Changing `Config` while a session is starting or running throws `InvalidOperationException`.
- When `ServerUrl` or `HttpBackend` changes, the HTTP client is recreated on the next lobby request and login happens again.
- Values set from code rather than the config: `runner.DeviceId`, `runner.DisplayName`, `runner.SceneManager`, `runner.Prefabs`, `runner.SteamPlatform`.
- `Mode` can also be changed before a session. One build can alternate between Server mode and Steam mode.
