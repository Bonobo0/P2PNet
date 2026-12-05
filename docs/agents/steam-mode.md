---
title: Steam mode - Steam Lobby rooms and Steam Datagram Relay transport
doc_id: agents.client.steam
audience: ai-agent
layer: core
summary: The Steam operating mode (NetworkConfig.Mode = Steam) that replaces the P2PNet server with Steam lobbies for room create/list/join/invite and Steam Datagram Relay for game data - IRoomConnection abstraction, ISteamPlatform, SteamLobbyClient, SteamRoomConnection (host-published room state, membership, host succession, kick, properties, links), NetworkManager Steam APIs, the Steamworks.NET adapter assembly, lobby data format, settings, errors, tests, and how to apply it to a game project.
keywords: [Steam, Steam mode, NetworkMode, Steam Lobby, Steam Datagram Relay, SDR, ISteamNetworkingMessages, ISteamMatchmaking, Steamworks.NET, com.rlabrecque.steamworks.net, STEAMWORKS_NET, steam_appid.txt, IRoomConnection, IRoomControl, IPeerLinks, ISteamPlatform, SteamworksPlatform, SteamLobbyClient, SteamRoomTicket, SteamRoomConnection, SteamRoomState, SteamLobbyData, SteamLobbyType, SteamSettings, LinkType.Steam, lobby owner, host succession, invite, JoinSteamLobbyAsync, OpenSteamInviteDialog, SteamJoinRequested, steam_unavailable, FakeSteamNetwork, SteamWorld, InlineAwaitable, P2PNet.Steam]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/IRoomConnection.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/ISteamPlatform.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/SteamLobbyData.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/SteamRoomState.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/SteamLobbyClient.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/SteamRoomConnection.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/SteamRoomConnection.Membership.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Steam/SteamRoomConnection.Links.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Steam.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkConfig.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Steam/SteamworksPlatform.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Steam/P2PNet.Steam.asmdef
  - unity/Packages/com.bonobo.p2pnet/Tests/Shared/FakeSteam.cs
  - dotnet/P2PNet.Core.Tests/Steam
  - scripts/pack_unity_dll.py
related: [agents.client.lobby, agents.client.links, agents.client.migration, agents.client.session, agents.unity.manager, agents.unity.config, agents.dev.testing, agents.dev.release]
canonical_human_docs: [docs/guide/13-steam.md, docs/architecture.md, docs/protocol.md]
---

# Steam mode - Steam Lobby rooms and Steam Datagram Relay transport

## What Steam mode is

P2PNet has two operating modes selected by `NetworkConfig.Mode` (`NetworkMode.Server` default, `NetworkMode.Steam`). Server mode uses the P2PNet server (REST lobby, hole punching, UDP relay). Steam mode needs no P2PNet server: a room is a Steam lobby, and game data travels over Steam Datagram Relay through `ISteamNetworkingMessages`. The session layer (Tick, snapshots, prediction, RPC, scenes, migration handling) and game code are identical in both modes.

| Server-mode responsibility of the server | Steam-mode replacement |
|---|---|
| Authentication | Steam account (SteamID64); Steam vouches for the sender |
| Room create/list/join by code/quick join | Steam lobby + lobby data search (`SteamLobbyClient`) |
| Membership, `PlayerRef` assignment, host and epoch | Room state published by the host (lobby owner) in lobby data (`SteamRoomConnection`) |
| NAT traversal and relay | Steam Datagram Relay |
| Host loss detection and new host choice | Steam lobby ownership transfer |

## Connection abstraction shared by both modes

`PKG/Runtime/Core/IRoomConnection.cs` defines what `NetworkSession` and the shared part of `NetworkManager` depend on:

- `IRoomConnection`: `Control`, `Links`, `Room`, `LocalPlayer`, `IsHost`, `Poll()`, `Leave()`, `Dispose()`.
- `IRoomControl`: `Room`, `Epoch`, `LastDisconnectCode`, `SetRoomProperties`, `Kick`, events `Joined`, `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `Closed(DisconnectCode)`.
- `IPeerLinks`: `Settings`, `Links`, `HostLink`, `TryGetLink`, `Send`, `Broadcast`, `SimulatedDrops`, events `LinkChanged`, `Received`.

Implementations: server mode `RoomConnection` (+ `ControlConnection`, `PeerLinkManager`), Steam mode `SteamRoomConnection` (implements all three). Rule: never use the server-only types in the session layer; when adding an interface member, implement it in both.

`NetworkManager.Connection` is `IRoomConnection`. `NetworkManager.ServerConnection` (`RoomConnection`) and `NetworkManager.SteamConnection` (`SteamRoomConnection`) expose the mode-specific object; the one not in use is null.

## Steam mode components

| Type | Location | Role |
|---|---|---|
| `ISteamPlatform` | `PKG/Runtime/Core/Steam` | The Steam features P2PNet uses (account, lobby, P2P messages). Core never references Steamworks |
| `SteamworksPlatform` | `PKG/Runtime/Steam` (asmdef `P2PNet.Steam`) | Steamworks.NET implementation; registers itself in `NetworkManager.SteamPlatformFactory` |
| `SteamLobbyClient` | Core | Counterpart of `LobbyClient`; returns `SteamRoomTicket` (lobby id + join nonce); throws `LobbyException` |
| `SteamRoomConnection` | Core (3 partial files) | Counterpart of `RoomConnection`; lifetime, membership/succession/kick/properties, links |
| `SteamRoomState`, `SteamLobbyData` | Core | Host-published room state and lobby data keys/encoding |
| `NetworkManager.Steam.cs` | `PKG/Runtime/Unity` | `SteamPlatform`, `SteamLobby`, lobby-id join, invites, auto-join on accepted invite |

## ISteamPlatform rules

- All calls and all callbacks/events happen on the one thread that calls `Poll()` (the main thread).
- Callbacks and events fire only inside `Poll()`, never inside the requesting call (immediate failures are deferred to the next `Poll()`).
- IDs are SteamID64; 0 means none.
- Received message buffers must be array-backed and are valid only during the handler.
- Changing the interface requires updating `SteamworksPlatform` and `PKG/Tests/Shared/FakeSteam.cs` together.

## Steam API threading (SteamLobbyClient)

Steam APIs must be called from the main thread. A lobby request has several steps (create lobby, then write lobby data). A normal `await` posts the continuation to the SynchronizationContext, and `ConfigureAwait(false)` moves it to the thread pool when the task completes on a thread that has a SynchronizationContext (the Unity main thread). `SteamLobbyClient` therefore awaits with `.Inline()` (`InlineAwaitable`), which runs the continuation synchronously on the completing thread. Every step runs inside `ISteamPlatform.Poll()` or `SteamLobbyClient.Update()`. A cancellation from another thread is only flagged and applied by `Update()`. A result that arrives after cancel/timeout is cleaned up (the late lobby is left). Test: `RequestSteps_RunOnThePollingThread_EvenWithASynchronizationContext`.

## Lobby data format (Steam mode)

Lobby data (only the lobby owner can write): `p2p.app` (AppKey, search namespace), `p2p.v` (`ProtocolInfo.Version`), `p2p.code` (6-char room code, same alphabet as server mode), `p2p.name`, `p2p.open` (`1`/`0`), `p2p.vis` (`1`/`0`), `p2p.state` (room state), `p2p.ban` (comma-separated SteamID64, newest 64), `p2p.m.<key>` (one metadata entry).

Metadata key encoding: UTF-8 bytes that are lowercase letters, digits, `_`, `-` stay as is; every other byte, including uppercase letters, becomes `%hh`. This keeps keys distinct even if Steam treats keys case-insensitively.

Room state `p2p.state`: `epoch;revision;hostId;nextPlayer;playerRef:steamId:linked:nonce,...` (unsigned decimals, `linked` is `0`/`1`, `nonce` lowercase hex). The whole value is ignored if any rule fails: wrong field count, epoch 0, host missing from the table, `playerRef` outside 1..65535, duplicate `playerRef` or SteamID, more than 64 members, `nextPlayer` not greater than every used `playerRef`, longer than 4096 chars.

Member data (only that member can write): `p2p.j` = `<protocol version>.<nonce>`; a new nonce per join. Full spec: `docs/protocol.md` section 8.

## Membership and PlayerRef assignment

1. The client joins the Steam lobby and writes its join marker to member data.
2. The host (lobby owner) adds the member to the table with the next `PlayerRef` and publishes the state.
3. The client is joined (`Joined` event) when it finds its SteamID with its own nonce in the published table.

- `PlayerRef` values are never reused. The same account leaving and rejoining gets a new nonce, so the host removes the old entry (`MemberLeft`) and assigns a new `PlayerRef`.
- The host does not accept members without a join marker, with another protocol version, or in the ban list.
- Processing model: `SteamRoomConnection.Evaluate` reconciles against the current lobby state instead of mutating per callback. Steam callbacks only trigger a re-evaluation, and it also runs every `SteamSettings.ReconcileIntervalSeconds` (1 s). Missed or reordered callbacks converge to the same result.
- A non-host applies a published state only if it is newer: higher epoch, or same host with higher revision. Same epoch with a different host is accepted only if that host is the actual lobby owner.
- Event order matches server mode: member left, then host migrated, then member joined. The host creates the member link before raising `MemberJoined`.

## Game links over Steam Datagram Relay

- No negotiation: `ISteamNetworkingMessages` opens a session on first send. The client creates its host link when joined; the host creates a member link when it accepts the member. The session always starts with the client's `Hello`.
- Session requests and received messages are accepted only from table members (host side) or the current host (client side).
- Messages larger than `MaxGamePacketBytes + 16` or empty are dropped. Reliable deliveries map to Steam reliable (delivered as `ReliableOrdered`), others to unreliable.
- `LinkType.Steam` (value 4) is local only; it is never put in server control messages.
- When the host receives the first game data from a member it marks the member `linked` and republishes. `linked` means "has game state" and is used to pick succession candidates.
- On `SessionFailed` the client replaces the host link object, which makes `NetworkSession` resend `Hello` and re-open the Steam session. If no host data arrives and the host does not change within `SteamHostTimeoutSeconds` (default 30), the connection closes.
- `LinkSettings.Simulated*` applies to Steam links too. `ForceRelay`, `PunchTimeoutMs`, `DisconnectTimeoutMs`, `LocalPort` are unused in Steam mode.

## Host succession in Steam mode

- Graceful leave: the leaving host transfers lobby ownership (`SetLobbyOwner`) to the `linked` member with the lowest ping, then leaves.
- Crash: Steam removes the disconnected host from the lobby and gives ownership to a remaining member of its choosing. The delay is decided by Steam.
- The new owner bumps the epoch and publishes a table without departed members and the old host (`Claim`). Other peers raise `HostMigrated`; from there `NetworkSession` migration is the same as server mode.
- If the new owner is not `linked` (still joining, no game state) it hands ownership to a `linked` member; it becomes host only when there is none.
- Ownership transfer and lobby leave are separate callbacks, so the new host remembers the old host's join nonce and does not re-accept that entry while the old host is still listed.

## Kick, bans, room properties

- `Kick(player)`: host adds the SteamID to the ban list (lobby data, newest 64) and removes the member from the table. The kicked client closes with `DisconnectCode.Kicked` (Unity `ShutdownReason.Kicked`) and leaves the lobby itself. `SteamLobbyClient` rejects banned accounts before joining (`banned`), and the host never accepts them.
- Limitation: Steam lobbies have no force-remove API. A tampered client can keep occupying a lobby slot but gets no `PlayerRef` and the host does not accept its session.
- `SetRoomProperties`: `isOpen` also calls `SetLobbyJoinable`; metadata is replaced as a whole. Non-hosts re-read lobby data and raise `PropertiesChanged`.
- Room passwords are not supported (`invalid_request`); use `SteamLobbyType.Private`/`FriendsOnly` and invites.

## NetworkManager APIs in Steam mode

- Same room APIs: `CreateRoomAsync`, `JoinRoomAsync(code)`, `QuickJoinAsync`, `ListRoomsAsync`, `Shutdown`, `SetRoomProperties`, `Kick`, `LoginAsync` (returns the Steam identity; no server login).
- Steam-only: `IsSteamMode`, `SteamPlatform {get;set}`, `SteamLobby`, `SteamConnection`, `SteamLobbyId`, `JoinSteamLobbyAsync(lobbyId)`, `JoinRoomAsync(RoomSummary)` (lobby id in Steam mode, code in server mode), `StartAsync(SteamRoomTicket)`, `InviteSteamFriend(steamId)`, `OpenSteamInviteDialog()`, `TryGetSteamId(player, out id)`, event `SteamJoinRequested(lobbyId)`, static `SteamPlatformFactory`.
- `CreateRoomOptions.SteamLobbyType`: `Public` (default), `Invisible`, `FriendsOnly`, `Private`. Join by room code uses lobby search, so it only finds `Public` and `Invisible` lobbies.
- Accepted invite / "Join Game" from the friends list / launch argument `+connect_lobby <id>` raise `SteamJoinRequested`; with `SteamAutoJoinInvites` (default true) the manager leaves the current room and joins.
- `NetworkManager.Update` polls Steam when there is no session (to receive invites); during a session the session polls it.
- `DisplayName`, `DeviceId`, `ServerUrl`, `HttpBackend` are unused; names are Steam persona names; `MemberInfo.AccountId` is the SteamID64 string; `Room.RoomId` is the lobby id string.

## Steam mode settings (NetworkConfig)

| Field | Default | Meaning |
|---|---|---|
| `Mode` | `Server` | `Steam` enables Steam mode |
| `AppKey` | `dev-app-key` | lobby search namespace; only rooms with the same value are listed/joinable |
| `SteamLobbyDistance` | `Default` | search distance for list and quick join; code join always searches worldwide |
| `SteamAutoJoinInvites` | true | auto-join on accepted invite |
| `SteamChannel` | 17 (`SteamSettings.DefaultChannel`) | `ISteamNetworkingMessages` channel; all peers must match |
| `SteamHostTimeoutSeconds` | 30 (min 5) | wait for host recovery or succession after the host session failed |

## Steam mode errors

`LobbyException.ErrorCode` additions: `steam_unavailable` (Steam client not running / not logged in / no `steam_appid.txt` / adapter missing), `steam_error`, `protocol_mismatch`. Reused codes: `room_not_found`, `room_full`, `room_closed`, `banned`, `rate_limited`, `no_room_available`, `invalid_request`, `network_error` (no Steam backend or request timeout). Branch on `ErrorCode`; `StatusCode` is informational in this mode.

## Steamworks.NET adapter assembly and packaging

- `P2PNet.Steam.asmdef`: compiled only when the package `com.rlabrecque.steamworks.net` is present (`versionDefines` → `P2PNET_STEAMWORKS`), only for Editor and desktop standalone, `autoReferenced: false`. Nothing references it; it registers itself via `[RuntimeInitializeOnLoadMethod(SubsystemRegistration)]` and is kept by `[assembly: AlwaysLinkAssembly]`.
- `SteamworksPlatform`: uses an already-initialized Steam (game's own `SteamAPI.Init`) without shutting it down, otherwise initializes and shuts down itself; retries initialization every 2 s while unavailable; process-wide singleton `SteamworksPlatform.Shared`.
- Binary package (`scripts/pack_unity_dll.py`): `Runtime/P2PNet.Steam.dll` with `defineConstraints: STEAMWORKS_NET` (symbol added by Steamworks.NET's editor script) and `isExplicitlyReferenced: 1`. Three cases were verified in an empty batchmode project: package + symbol (adapter loads), symbol only (DLL fails to load but game assemblies still load), neither (DLL not loaded). The dev project `unity/Packages/manifest.json` must include Steamworks.NET for packing.

## How to apply Steam mode to a game project

1. Add `com.rlabrecque.steamworks.net` `2025.165.0` to `Packages/manifest.json` (dependency and OpenUPM scope).
2. Update the P2PNet package (source package: new version; binary package: rerun `scripts/pack-unity-dll.sh --install <project>`).
3. Put the Steam App ID in `steam_appid.txt` at the project root (480 for development) and restart the editor.
4. Set `NetworkConfig.Mode = Steam` and a game-specific `AppKey`.
5. Code changes: `runner.Connection` is `IRoomConnection` (use `runner.ServerConnection` for `Control.State`, `Control.ServerRttMs`, `Transport`); handle `LinkType.Steam` in `switch` code; remove password use; add an invite button (`OpenSteamInviteDialog`).
6. Test with two Steam accounts on two machines (one machine has one account).

## Tests for Steam mode

- dotnet `dotnet/P2PNet.Core.Tests/Steam`: `SteamLobbyDataTests`, `SteamLobbyClientTests`, `SteamRoomConnectionTests`, `SteamSessionTests`, helper `SteamWorld`/`SteamPeer`; in-memory `FakeSteamNetwork`/`FakeSteamPlatform` from `PKG/Tests/Shared/FakeSteam.cs`. No server, no sockets. Await lobby tasks with `world.Await(task)` (requests only progress while polling).
- Unity PlayMode `SteamModePlayModeTests` (fake Steam, several `NetworkManager`s, no server), EditMode `SteamModeTests`.
- Real Steam `SteamworksLiveTests`: ignored unless the Steamworks.NET package is installed and the Steam client is running; covers only what one account can do.

## Verification status of Steam mode

Verified with real Steam (macOS editor, one account, App ID 480): initialization, lobby creation, room info in lobby data, property change, lobby search, host session ticks, leaving the lobby. Verified in a real game project with four different accounts: joining, SDR game data, host succession (migration), on Windows, macOS and Linux player builds and on IL2CPP builds. Invites were also verified to work. Not verified: the invite overlay (it did not appear with the test App ID).
