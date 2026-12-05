---
title: Lobby client and room APIs (Core LobbyClient + Unity NetworkManager)
doc_id: agents.client.lobby
audience: ai-agent
layer: core+unity
summary: Client-side lobby - LobbyClient REST calls and IHttpTransport, NetworkManager room APIs (Create/Join/QuickJoin/List/StartAsync), guest login and token refresh, device ID and InstanceSlot rules, display names, in-room host controls, timeouts and cancellation, and all lobby/connect/shutdown error codes.
keywords: [LobbyClient, IHttpTransport, HttpClientTransport, UnityWebRequestHttpTransport, HttpBackend, CreateRoomAsync, JoinRoomAsync, QuickJoinAsync, ListRoomsAsync, StartAsync, LoginAsync, device ID, InstanceSlot, PlayerPrefs, display name, LobbyException, NetworkConnectException, ShutdownReason, RoomView, SetRoomProperties, Kick, ConnectTimeoutSeconds, JSON parser]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Lobby/LobbyClient.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Lobby/LobbyModels.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Lobby/HttpTransport.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Json/Json.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Room/RoomView.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/InstanceSlot.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Lobby/UnityWebRequestHttpTransport.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkCallbacks.cs
related: [agents.client.steam, agents.server.rooms, agents.server.auth, agents.client.links, agents.unity.manager, agents.dev.troubleshooting]
canonical_human_docs: [docs/guide/03-lobby-and-rooms.md, docs/architecture.md#74-session-lifetime-and-callbacks]
---

# Lobby client and room APIs (Core LobbyClient + Unity NetworkManager)

This document describes server mode (`NetworkConfig.Mode = Server`, the default). In Steam mode the same session layer runs on Steam lobbies and Steam Datagram Relay; see [steam-mode.md](steam-mode.md).

## Lobby layering

- `LobbyClient` (Core) performs REST calls to the server. It is engine-independent and uses `IHttpTransport` for HTTP and the built-in `Json` parser (no reflection, IL2CPP safe).
- `NetworkManager` (Unity) wraps `LobbyClient` (`runner.Lobby`) and adds guest auto-login, session start, and waiting until the session is running.
- `RoomConnection.Join(ticket)` turns a `JoinTicketInfo` into a UDP control connection (see [connectivity-links-nat-relay.md](connectivity-links-nat-relay.md)).

## HTTP transport selection (`IHttpTransport`, `HttpBackend`)

| Implementation | Where |
|---|---|
| `HttpClientTransport` | Core; used by tests, CLI, and Unity for `http://` |
| `UnityWebRequestHttpTransport` | `PKG/Runtime/Unity/Lobby/` |

`NetworkConfig.HttpBackend`: `Auto` (UnityWebRequest for `https://`, HttpClient for `http://`), `UnityWebRequest` (needs Player Settings "Allow downloads over HTTP" for `http://`), `HttpClient`. In release builds (neither `Application.isEditor` nor `Debug.isDebugBuild`), a non-loopback `http://` URL never uses HttpClient: `CreateHttpTransport` logs an error and uses UnityWebRequest, so the device ID and bearer token are not sent in cleartext unless Player Settings allow HTTP. Reason: Unity 6 blocks plaintext HTTP in UnityWebRequest by default. Changing `ServerUrl` or `HttpBackend` recreates the HTTP client and forces re-login on the next lobby call.

## LobbyClient API

| Member | Purpose |
|---|---|
| `LobbyClient(string baseUrl, IHttpTransport transport)` | construct |
| `LoginGuestAsync(appKey, deviceId, displayName, ct)` | POST `/v1/auth/guest`, stores `Session` |
| `SetSession(AuthSession)` | inject a token from external auth (no auto-refresh) |
| `CreateRoomAsync(CreateRoomOptions)` | POST `/v1/rooms` → `JoinTicketInfo` |
| `JoinByCodeAsync(code, password, ct)` | POST `/v1/rooms/join` |
| `QuickJoinAsync(QuickJoinOptions)` | POST `/v1/rooms/quick-join` |
| `ListRoomsAsync(RoomListQuery)` | GET `/v1/rooms` → `RoomListPage` |
| `Session`, `IsLoggedIn`, `BaseUrl`, `RequestTimeout` | state |

DTOs (`LobbyModels.cs`): `CreateRoomOptions{Name, int? MaxPlayers, bool? IsVisible, bool? IsOpen, Password, Metadata}`, `QuickJoinOptions{Filter, CreateIfNone}`, `RoomListQuery{Offset=0, Limit=20, Filter}`, `RoomListPage{Rooms, Total, Offset, Limit}`, `RoomSummary{RoomId, Code, Name, PlayerCount, MaxPlayers, IsOpen, IsVisible, HasPassword, Metadata}`, `JoinTicketInfo{Room, JoinTicket, ExpiresInSeconds, UdpHost, UdpPort}`, `AuthSession{AccessToken, AccountId, DisplayName, ExpiresAtUtc}`, `DeviceIdentity.NewDeviceId()` (128-bit random, 32 hex chars).

## NetworkManager room APIs

| Method | Behavior |
|---|---|
| `LoginAsync(ct)` | guest login (room APIs do this automatically) |
| `CreateRoomAsync(CreateRoomOptions = null, ct)` | login if needed → POST rooms → join → wait until host session `Started` |
| `JoinRoomAsync(code, password = null, ct)` | login → join by code → join → wait until link + handshake complete |
| `QuickJoinAsync(QuickJoinOptions = null, ct)` | login → quick join → join → wait; `runner.IsHost` tells whether a room was created |
| `ListRoomsAsync(RoomListQuery = null, ct)` | login → list |
| `StartAsync(JoinTicketInfo, ct)` | start a session from a ticket obtained elsewhere; does **not** log in |
| `Shutdown()` | leave room and clean up; cancels an in-progress join |

- One `NetworkManager` runs one session at a time. Calling a room API while a session is starting or running throws `InvalidOperationException`; call `Shutdown()` first.
- `runner.IsStarting` is true during login/connect/handshake (use to disable UI).
- For external auth, use `runner.Lobby.SetSession(...)` + `runner.Lobby.*` + `runner.StartAsync(ticket)`; NetworkManager room APIs would re-login as guest.

## Room option defaults and limits (client view)

| Option | Default | Limits |
|---|---|---|
| `Name` | `"{displayName}'s room"` | control chars removed, 32 chars |
| `MaxPlayers` | 8 | 2–8 |
| `IsVisible` | true | list and quick join exposure |
| `IsOpen` | true | false → no one can join |
| `Password` | none | ≤64 chars; empty = none |
| `Metadata` | none | ≤16 entries, key 1–64 bytes, value ≤256 bytes, total ≤1024 bytes UTF-8 |

Codes are case-insensitive; spaces and `-` are ignored. Password rooms require the password on rejoin too. Kicked accounts get `banned` while the room exists.

## Guest login and token refresh

- Room APIs log in automatically if not logged in.
- The server derives the guest account from app key + device ID.
- Tokens (default 60 min) are refreshed once 1 minute before expiry or after a 401.
- Changing `DeviceId` or `DisplayName` after login triggers re-login on the next room API call.

## Device ID rules (`NetworkManager.DeviceId`, `InstanceSlot`)

Default: 128-bit random hex (32 chars), created on first use and stored in PlayerPrefs.

| Environment | PlayerPrefs key |
|---|---|
| Build, first instance (slot 0) | `P2PNet.DeviceId` |
| Concurrent desktop build instances | `P2PNet.DeviceId.1`, `.2`, … (up to 16 slots) |
| Editor | `P2PNet.DeviceId.<project path hash>` (from `Application.dataPath`; no slot) |

- Why: one account can be in a room once; a second connection of the same account `Replaced`s the first, so concurrent instances need different accounts.
- `InstanceSlot` listens on a loopback TCP port (16 ports starting at an app-derived base) to claim a slot. The OS frees the port on exit, including `kill -9`. Lock files were rejected because Mono/IL2CPP do not guarantee cross-process locking.
- Beyond 16 instances: a non-persisted temporary ID.
- Editor clones (Multiplayer Play Mode, ParrelSync) differ by project path, so they get different accounts.
- Override before login: `runner.DeviceId = "...";` (16–128 chars), e.g. `DeviceIdentity.NewDeviceId()` in tests.
- The device ID is the guest account's credential; never display or share it.
- Verified on macOS Mono builds (two instances, normal exit and `kill -9` slot reuse). Also verified in a real game project on Windows, macOS and Linux player builds and IL2CPP builds.

## Display name resolution

`runner.DisplayName` → `NetworkConfig.DefaultDisplayName` → server-assigned `Guest-xxxx`. Server trims, strips control chars, cuts to 32 chars. In-room names: `runner.GetPlayerName(player)` (name at join time, fixed for the room's lifetime).

## In-room state (`RoomView`, `runner.Room`)

| Member | Meaning |
|---|---|
| `RoomId`, `Code`, `Name`, `MaxPlayers` | room info |
| `IsOpen`, `IsVisible`, `HasPassword`, `Metadata` | properties |
| `Host`, `LocalPlayer`, `IsHost` | roles |
| `Members` | `PlayerRef` → `MemberInfo{Player, DisplayName, AccountId, Link}`, ordered by PlayerRef |
| `PlayerCount`, `Epoch`, `TryGetMember(player, out member)` | |

`RoomView` is updated by control messages. `runner.Players` lists players for which `OnPlayerJoined` fired; `runner.LocalPlayer`, `runner.IsHost`, `runner.IsClient` give this peer's role.

### Host-only room controls

- `runner.SetRoomProperties(isOpen: null, isVisible: null, metadata: null)` — metadata is replaced wholesale; broadcast to all and reflected in lobby list immediately. Typical: `isOpen: false` when the match starts.
- `runner.Kick(player)` — bans the account for the room's lifetime.
- Called by a non-host → server rejects with `ServerError NotHost` (warning log).

## Join timeouts and cancellation

- Whole join (UDP connect, link, handshake) must finish within `ConnectTimeoutSeconds` (20); otherwise `NetworkConnectException("timed out while joining the room (state: ...)")`. The state tells where it stalled (`WaitingForRoom`, `Linking`, `Handshaking`).
- Join tickets expire in 30 s.
- Passing a `CancellationToken` or calling `Shutdown()` mid-join cancels: the Task ends with `OperationCanceledException` and `OnConnectFailed` is **not** raised.
- Other failures raise `OnConnectFailed(error)` and throw.

## LobbyException.ErrorCode (REST stage)

| Code | HTTP | Meaning |
|---|---|---|
| `room_not_found` | 404 | wrong code or room closed |
| `wrong_password` | 403 | password mismatch |
| `banned` | 403 | kicked from this room |
| `room_full` | 409 | no space (reservations count) |
| `room_closed` | 409 | `IsOpen = false` |
| `no_room_available` | 404 | quick join without `CreateIfNone` found nothing |
| `too_many_rooms` | 429 | creation limit |
| `rate_limited` | 429 | retry later (also room password lockout) |
| `invalid_request` | 400 | bad input (message has the reason) |
| `invalid_credentials` | 401 | app key not registered |
| `unauthorized` | 401 | invalid token |
| `network_error` | 0 | server unreachable (address, firewall, down, timeout, insecure HTTP blocked) |
| `invalid_response` | 200 | unexpected response format (version mismatch) |

`LobbyException.StatusCode` holds the HTTP status (0 for network errors).

## NetworkConnectException.Code (UDP stage, `DisconnectCode`)

| Code | Meaning |
|---|---|
| `InvalidTicket` | ticket expired or used |
| `RoomFull` | full at UDP join |
| `RoomClosed` | room vanished/closed at UDP join |
| `ProtocolMismatch` | client/server protocol versions differ |
| `Kicked` | banned account |
| `None` | disconnect or timeout (see message); also when UDP port is blocked |

## ShutdownReason (session ended after it started)

| Value | Meaning |
|---|---|
| `Requested` | app called `Shutdown()` |
| `Disconnected` | lost server connection |
| `Kicked` | host kicked this player |
| `ServerShutdown` | server stopped |
| `MigrationFailed` | could not resync with the new host within `MigrationTimeoutSeconds` |
| `Replaced` | another connection of the same account entered the room |

Spawned objects are already cleaned up when `OnShutdown` fires.

## Error handling pattern

```csharp
try { await runner.JoinRoomAsync(code, password); }
catch (LobbyException ex) when (ex.ErrorCode == "wrong_password") { ShowPasswordPrompt(); }
catch (LobbyException ex) { ShowError($"{ex.ErrorCode}: {ex.Message}"); }        // REST stage
catch (NetworkConnectException ex) { ShowError($"({ex.Code}) {ex.Message}"); }   // UDP stage
catch (OperationCanceledException) { /* user cancelled */ }
```

## Tests for lobby behavior

`dotnet/P2PNet.Core.Tests/Lobby/LobbyClientTests.cs`, `Lobby/JsonTests.cs`, `PKG/Tests/EditMode/JsonTests.cs`, EditMode instance-slot tests in `UnityLayerTests.cs`.
