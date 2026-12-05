---
title: Unity NetworkConfig settings reference
doc_id: agents.unity.config
audience: ai-agent
layer: unity
summary: Every NetworkConfig field with default, range, and effect; config lookup order; which values follow the host; mapping to Core SessionSettings/LinkSettings/TransportSettings; runtime override rules; and how to add a new config field.
keywords: [NetworkConfig, ScriptableObject, ServerUrl, AppKey, HttpBackend, RequestTimeoutSeconds, ConnectTimeoutSeconds, DefaultDisplayName, TickRate, SendRate, InputMarginTicks, MaxResimulationTicks, MigrationTimeoutSeconds, ForceRelay, PunchTimeoutMs, DisconnectTimeoutMs, LocalPort, SimulatePhysics, RunInBackground, PrefabTable, SimulatedLatencyMs, SimulatedJitterMs, SimulatedLossPercent, LogLevel, CreateSessionSettings, Resources, Mode, NetworkMode, SteamLobbyDistance, SteamAutoJoinInvites, SteamChannel, SteamHostTimeoutSeconds, CreateSteamSettings]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkConfig.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/SessionSettings.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Links/PeerLinkManager.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Transport/P2PTransport.cs
related: [agents.client.steam, agents.unity.manager, agents.client.session, agents.client.links, agents.dev.recipes]
canonical_human_docs: [docs/guide/10-configuration.md]
---

# Unity NetworkConfig settings reference

## Config lookup order

`NetworkManager.Awake` uses the first available:

1. Inspector `Config` field.
2. `Resources/NetworkConfig` (`NetworkConfig.ResourcesPath`; created by **P2PNet → Create Config Assets** at `Assets/P2PNet/Resources/NetworkConfig.asset`).
3. `NetworkConfig.CreateDefault()` temporary instance.

Also creatable via **Create → P2PNet → Network Config**.

## Mode section

| Field | Default | Meaning |
|---|---|---|
| `Mode` | `Server` | `NetworkMode.Server`: P2PNet server (REST lobby, hole punching/relay). `NetworkMode.Steam`: Steam lobbies + Steam Datagram Relay, no server |

Steam-only fields: `SteamLobbyDistance` (`Default`), `SteamAutoJoinInvites` (true), `SteamChannel` (17), `SteamHostTimeoutSeconds` (30, min 5) → `CreateSteamSettings()` (`SteamSettings`). In Steam mode `AppKey` is the lobby search namespace, and `ServerUrl`, `HttpBackend`, `DefaultDisplayName`, `ForceRelay`, `PunchTimeoutMs`, `DisconnectTimeoutMs`, `LocalPort` are unused. Details: [steam-mode.md](steam-mode.md#steam-mode-settings-networkconfig).

## Server section

| Field | Default | Meaning |
|---|---|---|
| `ServerUrl` | `http://127.0.0.1:8080` | REST base URL; `https://` in production |
| `AppKey` | `dev-app-key` | must be in server `Auth:AppKeys`; not secret |
| `HttpBackend` | `Auto` | `Auto` (https→UnityWebRequest, http→HttpClient), `UnityWebRequest`, `HttpClient`; in release builds non-loopback `http://` always uses UnityWebRequest (error logged) |
| `RequestTimeoutSeconds` | 15 (min 1) | per REST request |
| `ConnectTimeoutSeconds` | 20 (min 1) | whole room join (UDP, link, handshake) |

## Player section

| Field | Default | Meaning |
|---|---|---|
| `DefaultDisplayName` | "" | fallback display name; empty → server `Guest-xxxx`; `runner.DisplayName` wins |

## Session section (host values apply where noted)

| Field | Default | Range | Notes |
|---|---|---|---|
| `TickRate` | 30 | 1–120 | host value |
| `SendRate` | 30 | 1–TickRate | host value; non-divisor rounds to nearest Tick interval |
| `InputMarginTicks` | 2 | 0–30 | per peer; raise for high jitter |
| `MaxResimulationTicks` | 32 | 1–60 | per peer |
| `MigrationTimeoutSeconds` | 10 | ≥1 | per peer |

After migration the new host keeps the old host's TickRate/SendRate.

## Links section

| Field | Default | Meaning |
|---|---|---|
| `ForceRelay` | false | never punch; always relay |
| `PunchTimeoutMs` | 3000 (min 100) | relay fallback delay |
| `DisconnectTimeoutMs` | 5000 (min 1000) | UDP timeout (server + direct links) |
| `LocalPort` | 0 | fixed local UDP port only for firewall rules |

## Simulation section

| Field | Default | Meaning |
|---|---|---|
| `SimulatePhysics` | true | `Physics.simulationMode = Script` during session, `Physics.Simulate` per Tick |
| `RunInBackground` | true | sets `Application.runInBackground`; keep on (backgrounded host freezes everyone) |

## Prefabs section

| Field | Default | Meaning |
|---|---|---|
| `PrefabTable` | none | added to `runner.Prefabs` at session start |

## Debug section

| Field | Default | Meaning |
|---|---|---|
| `SimulatedLatencyMs` | 0 | receive delay for game data (both sides ≈ 2× RTT) |
| `SimulatedJitterMs` | 0 | Unreliable only |
| `SimulatedLossPercent` | 0 (0–50) | Unreliable only |
| `LogLevel` | `Info` | `Debug`/`Info`/`Warning`/`Error`; output with `[P2PNet]` prefix |

Simulation applies only to Direct/Relay game data, not the control connection; reliable messages are delayed in order and never dropped. Suggested dev values: 75 ms / 10 ms / 2%. Must be 0 in release builds.

## Mapping to Core settings

| Method | Produces | Fields |
|---|---|---|
| `CreateSessionSettings()` | `SessionSettings` | TickRate, SendRate, InputMarginTicks, MaxResimulationTicks, MigrationTimeoutSeconds |
| `CreateLinkSettings()` | `LinkSettings` | ForceRelay, PunchTimeoutMs, Simulated* |
| `CreateTransportSettings()` | `TransportSettings` | LocalPort, DisconnectTimeoutMs |
| `CreateHttpTransport()` | `IHttpTransport` | per `HttpBackend` and URL scheme; release build + non-loopback `http://` → UnityWebRequest + error log (`IsDevelopmentBuild` hook for tests) |

## Changing config at runtime

```csharp
// only when no session is starting/running; copy to avoid editing the asset
var config = Instantiate(runner.Config);
config.ServerUrl = "https://p2pnet.example.com";
runner.Config = config;
```

- Assigning during a session → `InvalidOperationException`.
- Changing `ServerUrl`/`HttpBackend` → new HTTP client and re-login on next lobby call.
- Values set in code instead of config: `runner.DeviceId`, `runner.DisplayName`, `runner.SceneManager`, `runner.Prefabs`.

## Adding a new NetworkConfig field

1. Add the field in `NetworkConfig.cs` under the right `[Header]` with `[Tooltip]` and `[Range]`/`[Min]`.
2. If Core has a matching setting, pass it in `CreateSessionSettings`/`CreateLinkSettings`/`CreateTransportSettings` and add range checks to the Core `Validate`.
3. If it must follow the host, carry it in `SessionInfoMessage` (wire change → `docs/protocol.md`, version policy).
4. Update `docs/guide/10-configuration.md` and this file.
