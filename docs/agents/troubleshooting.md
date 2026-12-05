---
title: Troubleshooting - symptom to cause to fix
doc_id: agents.dev.troubleshooting
audience: ai-agent
layer: dev
summary: Lookup tables mapping observed symptoms, exceptions, and log messages to root causes and fixes, grouped by server connection, room join, connection quality, objects/sync, input/movement, compilation/codegen, and editor issues.
keywords: [troubleshooting, error, symptom, fix, network_error, Insecure connection not allowed, invalid_credentials, rate_limited, timed out while joining, WaitingForRoom, Linking, Handshaking, InvalidTicket, Replaced, RoomClosed, unknown prefab id, not a registered network prefab, WriteState failed, ReadState failed, Unexpected end of data, is not allowed to call it, has no RPC, mispredictions, jitter, double jump, relay rate limit, P2PN001, partial, asmdef, deviceId must be 16-128 characters]
related: [agents.dev.debugging, agents.client.lobby, agents.client.prediction, agents.unity.objects, agents.sourcegen]
canonical_human_docs: [docs/guide/12-troubleshooting.md]
---

# Troubleshooting - symptom to cause to fix

Enable `NetworkConfig.LogLevel = Debug` first; see [debugging-and-cli.md](debugging-and-cli.md).

## Cannot reach the server

| Symptom | Cause | Fix |
|---|---|---|
| `network_error` + `Insecure connection not allowed` | `http://` requested via UnityWebRequest; release builds use UnityWebRequest for non-loopback `http://` even with `Auto`/`HttpClient` | use `https://` in production; for dev servers use the Editor or a Development Build with `HttpBackend` = `Auto` (default) or `HttpClient`, or allow HTTP in Player Settings |
| `network_error` (other) | server down, wrong `ServerUrl`, firewall | open `ServerUrl/healthz` from the device; on phones/other PCs `127.0.0.1` is the device itself — use the server's LAN IP |
| `invalid_credentials` (`unknown appKey`) | client `AppKey` not in server `Auth:AppKeys` | match them; Production has no `dev-app-key` |
| `rate_limited` (429) | >10 logins/10 s per IP or >30 room requests/10 s per account, >20 joins/60 s per IP, or room locked after 5 wrong passwords | wait (`Retry-After`); raise `RateLimits:*` on dev servers |
| Server won't start | missing/short signing key, bad proxy config, port in use | see [server-configuration-and-operations.md](server-configuration-and-operations.md#startup-failures) |

## Room join fails

| Symptom | Cause | Fix |
|---|---|---|
| Second instance on same PC closes the room (`RoomClosed`) or host disconnects with `Replaced` | both instances share a device ID (same account) | current builds use per-instance IDs automatically; rebuild old builds; or set distinct `runner.DeviceId` |
| `timed out while joining the room (state: WaitingForRoom)` | UDP server port unreachable | open UDP 9050; check join response `udp.host`/`udp.port` is externally reachable; set `Udp__PublicHost` |
| `timed out ... (state: Linking)` or `(state: Handshaking)` | no game link or host unresponsive | host frozen in background (`RunInBackground`)? test with `ForceRelay` |
| `InvalidTicket` | UDP not opened within 30 s after REST, or same account got a newer ticket | rejoin |
| `ProtocolMismatch` | client/server version differ | align versions |
| `room_full` though seats look free | reservations (30 s after ticket) count | retry shortly |
| `too_many_rooms` | >3 unclaimed rooms per account (e.g., repeated create + connect failures) | auto-cleaned after 60 s; fix the connect failure |
| `room_not_found` | wrong code or room closed | check code |

## Connection quality

| Symptom | Cause | Fix |
|---|---|---|
| always `Relay` | NAT blocks punching (symmetric, some mobile), `ForceRelay` on, UDP blocked between devices | check `runner.Connection.Links.HostLink.Type`; relay works but adds server round trip |
| server log `relay rate limit exceeded` | relay traffic over `Udp:Relay*` | shrink object state (quantize, lower SendRate) or raise limits |
| periodic disconnects | app backgrounded, network switch | keep `RunInBackground` on; mobile OS may suspend sockets |

## Objects and synchronization

| Symptom / log | Cause | Fix |
|---|---|---|
| `unknown prefab id 0x...` | client doesn't know the prefab | same build; rebake tables (**P2PNet → Rebake Prefab Tables**); same code-registered IDs |
| `... is not a registered network prefab` (Spawn) | host doesn't know the prefab | root `NetworkObject`; table linked in config; pass the prefab asset, not a scene instance |
| object at origin on clients | no `NetworkTransform`; Spawn position applies to host only | add `NetworkTransform` |
| position set in `Update` snaps back | `NetworkTransform.BeforeTick` restores simulated value | move in `FixedUpdateNetwork` or use `Teleport` |
| object falls/jitters on clients | local physics moving a proxy | add `NetworkRigidbody` (proxy kinematic) |
| `WriteState failed ... state is N bytes (max 900)` | object state too large | fewer/quantized fields; split into objects |
| `ReadState failed ... Unexpected end of data` | layout mismatch between peers | same build, same component order, `WriteState` must not vary byte count by condition |
| `... was destroyed locally, but only the host can despawn network objects` | client called `Destroy` | ask host via RPC; host `Despawn`s |
| scene object bound to wrong object / duplicated | scene contents differ | same build; no reordering after load |
| editor-vs-build session: client logs `ReadState failed on <scene object> ([Obj:0]): Unexpected end of data` once per scene object | old package: scene objects numbered by `GetRootGameObjects` order, which differs between editor and player | update package (scene order baked by `NetworkSceneOrderBaker`); rebuild the player |
| `RPC ... ignored: ... is not a spawned network object` | RPC before spawn/bind | call after `Spawned()` |
| `rpc ... is not allowed to call it (sources ...)` | caller role not in `Sources` | fix `[Rpc(...)]`; e.g., host is not InputAuthority of others' characters |
| `... has no RPC XXXXXXXX (peers built from different code?)` | different builds (RPC renamed) | same build |
| late joiner misses earlier events | RPCs aren't replayed | use `[Networked]` state |
| character disappears on scene change | spawned objects die with the scene | `PersistAcrossScenes` on the prefab, or respawn in `OnSceneReady` |

## Input and movement

| Symptom | Cause | Fix |
|---|---|---|
| input ignored | callbacks not registered; no Input Authority | put `OnInput` component on the NetworkManager GameObject or `AddCallbacks`; pass `inputAuthority` to `Spawn` |
| own character snaps back | prediction differs from host | check `Prediction.Mispredictions`; replace `Time.deltaTime` with `Runner.DeltaTime`; no state changes outside `FixedUpdateNetwork`; quantize; seeded randomness |
| double jump / missed jump | "pressed" in input; short taps lost | button edge pattern ([input-prediction-and-authority.md](input-prediction-and-authority.md#button-edge-detection-pattern)); latch taps in `Update` |
| sound plays multiple times | effect during resimulation | guard with `Runner.IsForward` |
| only diagonal movement stutters | old package bug (kinematic `MovePosition` cancelled every other Tick) | update package (fixed by `Physics.SyncTransforms` after `BeforeTick`) |
| remote characters stutter | heavy snapshot loss or low `SendRate` | check `SendRate`; disable Debug network simulation |
| minimizing host freezes everyone | host paused in background | `RunInBackground` on |

## Compilation and code generation

| Symptom | Cause | Fix |
|---|---|---|
| `RpcXxx` or generated property missing | class not `partial` (P2PN001) or generator not applied to that assembly | add `partial`; asmdef must reference `P2PNet.Unity` |
| `PlayerRef`, `BitWriter`, `LobbyException` not found | asmdef references missing | reference `P2PNet.Protocol`, `P2PNet.Core`, `P2PNet.Unity` (`PlayerRef`/`BitWriter` in Protocol; `CreateRoomOptions`/`LobbyException` in Core) |
| LiteNetLib errors / package resolution fails | OpenUPM registry missing | add `scopedRegistries` for `com.revenantx.litenetlib` |
| P2PN001–P2PN008 | generator diagnostics | see [source-generator.md](source-generator.md#diagnostics-never-change-meaning-of-an-existing-id) |
| generator never runs | DLL import settings changed | `P2PNet.SourceGen.dll` needs the `RoslynAnalyzer` label; reimport/redownload package |

## Editor issues

| Symptom | Cause | Fix |
|---|---|---|
| after editing scripts, login fails with `deviceId must be 16-128 characters` or scene objects break | old package: domain reload off + recompile restored runtime fields as empty values | update package (fields now `[NonSerialized]`) |
| editor and build appear as the same account | code sets the same `DeviceId` in both | use defaults (editor uses per-project-path key) |
| physics stays paused after play mode | session ended abnormally | `Physics.simulationMode` is restored on session cleanup and manager destroy; check Project Settings |
| editor console shows CS errors that seem stale | errors from mid-write auto-compiles | trust `console_status` `groundTruth.compilationFailed` |
| PlayMode run shows 0 tests on second run | domain reload disabled | runner auto-reloads scripts and reruns |
