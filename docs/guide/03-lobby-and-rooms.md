# 3. Lobby and rooms

[한국어](../ko/guide/03-lobby-and-rooms.md)

The room API is all on `NetworkManager`. It logs in automatically when needed and returns a `Task` that completes once you are in the room and the session has started.

This chapter covers Server mode. Steam mode uses the same API (passwords included), but accounts, room kinds, invites and some error codes differ. The differences are in [chapter 13, Steam mode](13-steam.md).

## Login and guest accounts

- The room API (`CreateRoomAsync`, `JoinRoomAsync`, `QuickJoinAsync`, `ListRoomsAsync`) logs in as a guest first if you are not logged in. To do it yourself, call `await runner.LoginAsync()`.
- The server creates a guest account from the **app key + device ID**. The same app key and device ID are always the same account.
- It logs in again once when the token (60 minutes by default) is within 1 minute of expiring or when the server returns 401.

### Device ID (`runner.DeviceId`)

The default is a 128-bit random value (32 hex characters) created on first use and stored in PlayerPrefs for reuse.

| Runtime environment | PlayerPrefs key |
|---|---|
| Build (first instance) | `P2PNet.DeviceId` |
| Several desktop builds running at the same time | From the second on: `P2PNet.DeviceId.1`, `.2`, … (up to 16) |
| Editor | `P2PNet.DeviceId.<hash of the project path>` |

- This rule makes several instances on the same PC use different accounts. An account can be in a room only once, so joining with the same account makes the server disconnect the earlier connection.
- The instance number is claimed by listening on a loopback TCP port (16 ports starting from a port derived from the app identifier). When the app exits (including a forced kill) the OS releases the port, so the next run uses the first ID again.
- If more than 16 are launched, the extra instances use a temporary ID that is not stored.
- To set it yourself, assign `runner.DeviceId = "...";` (16 to 128 characters) before logging in. Use this to supply an ID from your own account system, or to use a fresh account on every run in tests (`DeviceIdentity.NewDeviceId()`).
- **The device ID is equivalent to the guest account's password.** Do not show it on screen or share it with anyone.

### Display name (`runner.DisplayName`)

- Priority: `runner.DisplayName` → `DefaultDisplayName` in the config → `Guest-xxxx` assigned by the server.
- The server trims leading and trailing whitespace, removes control characters and truncates to 32 characters.
- If you change `DeviceId` or `DisplayName` after logging in, the next room API call logs in again.
- Read names inside a room with `runner.GetPlayerName(player)`. The name at join time is used until the room ends.

## Creating a room

```csharp
await runner.CreateRoomAsync(new CreateRoomOptions
{
    Name = "Friday party",
    MaxPlayers = 4,
    IsVisible = true,          // appears in the list and in quick join
    Password = null,
    Metadata = new Dictionary<string, string> { ["mode"] = "race", ["map"] = "canyon" },
});
Debug.Log("share this code: " + runner.Room.Code);
```

| Option | Default | Limits |
|---|---|---|
| `Name` | `"{display name}'s room"` | Control characters removed, 32 characters |
| `MaxPlayers` | 8 | 2 to 8 |
| `IsVisible` | true | Shown in the public list / quick join |
| `IsOpen` | true | When false nobody can join |
| `Password` | none | 64 characters or less. An empty string means none |
| `Metadata` | none | 16 entries or less, keys 1 to 64 bytes, values 256 bytes or less, 1024 bytes total or less (UTF-8) |

- The player who creates the room becomes the host. The task completes after the session has started as host (after `OnSessionStarted`).
- The name, maximum player count and password cannot be changed after creation. The host can change visible/open/metadata (see [Inside a room](#inside-a-room) below).
- The room code has 6 characters and does not use confusable characters (0, O, 1, I).
- Server limits: one account can create up to 3 rooms "that nobody has entered over UDP yet", and one account can also occupy at most 3 rooms at once (rooms it is a member of, rooms with a pending join reservation, created rooms nobody has entered yet). The whole server holds 10000 rooms by default. Beyond that, both creating and joining fail with `too_many_rooms`.

## Joining by code

```csharp
await runner.JoinRoomAsync("K663VS", password: null);
```

- The code is case-insensitive, and spaces and `-` are ignored.
- The task completes after the link to the host is established and the handshake (tick synchronization) is finished.
- A room with a password requires the password when rejoining too.
- A kicked account cannot re-enter that room while the room is alive (`banned`).

## Quick join

Enters a public room that matches the criteria, or creates a new one if there is none.

```csharp
await runner.QuickJoinAsync(new QuickJoinOptions
{
    Filter = new Dictionary<string, string> { ["mode"] = "race" },
    CreateIfNone = new CreateRoomOptions { Name = "Quick race", MaxPlayers = 6 },
});
bool iAmHost = runner.IsHost;   // host if a new room was created
```

- Candidates: rooms that are public (`IsVisible`), open (`IsOpen`), have no password and have free slots, and whose metadata **matches `Filter` exactly**.
- Order: rooms with more people → rooms created earlier.
- If `CreateIfNone` is null and no room matches, the error is `no_room_available`.
- When creating a new room, the `Filter` entries are merged into the metadata and the room is created public, open and without a password, so it becomes a quick join target for the next person.

## Public room list

```csharp
var page = await runner.ListRoomsAsync(new RoomListQuery
{
    Filter = new Dictionary<string, string> { ["mode"] = "race" },
    Offset = 0,
    Limit = 20,   // 1..50
});
foreach (var room in page.Rooms)
    Debug.Log($"{room.Code} {room.Name} {room.PlayerCount}/{room.MaxPlayers} locked={room.HasPassword}");
```

- Rooms in the list: public, open, with free slots, matching metadata. Password rooms are listed too (`HasPassword`).
- Sorting: most players first → oldest first. The total count is `page.Total`.
- `PlayerCount` includes join reservations that have not yet entered over UDP (30 seconds after the ticket is issued).
- The list is a snapshot at query time. The room may be full or closed by the time you join, so handle the errors.

## Inside a room

`runner.Room` (`RoomView`) is the current room information. It is kept up to date by control messages from the server.

| Member | Contents |
|---|---|
| `Code`, `Name`, `MaxPlayers` | Room information |
| `IsOpen`, `IsVisible`, `HasPassword`, `Metadata` | Properties |
| `Host`, `LocalPlayer`, `IsHost` | The current host and yourself |
| `Members` | `PlayerRef` → `MemberInfo` (`DisplayName`, `AccountId`, `Link`). In PlayerRef order |
| `PlayerCount` | Current number of members |
| `Epoch` | A number that goes up by 1 every time the host changes |

- `runner.Players`: the list of players for whom `OnPlayerJoined` has been received.
- `runner.LocalPlayer`, `runner.IsHost`, `runner.IsClient`: this peer's role.
- To join a room picked from the list, you can use `runner.JoinRoomAsync(room)` (`RoomSummary`). Server mode joins by room code, Steam mode by lobby ID.
- Host-only controls:
  - `runner.SetRoomProperties(isOpen: false)`: used, for example, to block joins once the game starts. `isVisible` and `metadata` can be changed too, and `metadata` is replaced **as a whole**. The change is announced to everyone and reflected in the lobby list immediately.
  - `runner.Kick(player)`: kicks the player. That account cannot enter this room again.
  - If a non-host peer calls these, the server rejects it and a warning is logged (`server error NotHost`).
- To leave a room, call `runner.Shutdown()`. Every spawned network object is removed (objects placed in the scene stay in the scene).
- One `NetworkManager` runs one session at a time. Calling another room API during a session throws `InvalidOperationException`. Call `Shutdown()` first.

## Session lifetime and callbacks

```mermaid
sequenceDiagram
  participant G as Game code
  participant M as NetworkManager
  participant S as Server
  participant H as Host
  G->>M: JoinRoomAsync(code)
  M->>S: Guest login (when needed)
  M->>S: POST /v1/rooms/join → join ticket
  M->>S: UDP control connection (submit ticket, within 30 s)
  S-->>M: RoomState (members, host)
  M->>H: Link negotiation (direct first, relay fallback)
  M->>H: Hello
  H-->>M: SessionInfo (tick rate, current tick, scene)
  M-->>G: OnSessionStarted, OnPlayerJoined (existing members and self)
  M-->>G: Task completes
```

| Callback | When | Who receives it |
|---|---|---|
| `OnSessionStarted` | The session's ticks start running (host: right after room creation, client: after the handshake) | Every peer |
| `OnPlayerJoined(player)` | Once for each member already present at session start (including yourself), then once for each member who joins later. Not raised again by migration | Every peer |
| `OnPlayerLeft(player)` | A member left (left, disconnected, kicked, the previous host) | Every peer |
| `OnInput(input)` | Local input on every forward tick | Every peer |
| `OnHostMigrated(becameHost)` | A host change finished | Every peer |
| `OnSceneLoaded(scene)` / `OnSceneReady(scene)` | Scene load finished / everyone finished loading (host) | [Chapter 8](08-scenes.md) |
| `OnShutdown(reason)` | A started session ended. Objects are already cleaned up | That peer |
| `OnConnectFailed(error)` | Login, the room request or the connection failed | That peer |

- Registering callbacks: `INetworkCallbacks` components on the same GameObject as `NetworkManager` are registered automatically in `Awake`. Otherwise register with `runner.AddCallbacks(obj)` / `RemoveCallbacks(obj)`. A component added with `AddComponent` after `NetworkManager.Awake` must also be registered by hand.
- Every callback is called on the main thread. If one callback throws, it is only logged, and the other callbacks and the network loop keep running.
- You may call `runner.Shutdown()` inside a callback. Cleanup happens after this frame's network processing finishes.

### Timeouts and cancellation

- The whole join (UDP connection, link, handshake) must finish within `ConnectTimeoutSeconds` (20 seconds by default). Otherwise you get `NetworkConnectException("timed out while joining the room (state: ...)")`.
- A join ticket is valid for 30 seconds only.
- Passing a `CancellationToken` to a room API or calling `runner.Shutdown()` while joining cancels the join. The `Task` then ends as cancelled (`OperationCanceledException`) and `OnConnectFailed` is not raised.
- `runner.IsStarting`: tells you whether a join is in progress. Use it to disable UI buttons.

## Error handling

```csharp
try
{
    await runner.JoinRoomAsync(code, password);
}
catch (LobbyException ex) when (ex.ErrorCode == "wrong_password")
{
    ShowPasswordPrompt();
}
catch (LobbyException ex)
{
    ShowError($"{ex.ErrorCode}: {ex.Message}");      // failure in the REST stage
}
catch (NetworkConnectException ex)
{
    ShowError($"could not connect ({ex.Code}): {ex.Message}");   // failure in the UDP stage
}
catch (OperationCanceledException)
{
    // cancelled by the user
}
```

### `LobbyException.ErrorCode` (REST stage)

| Code | HTTP | Meaning |
|---|---|---|
| `room_not_found` | 404 | No room matches the code (wrong code, room already closed) |
| `wrong_password` | 403 | Wrong password |
| `banned` | 403 | The account was kicked from this room |
| `room_full` | 409 | No free slot (including join reservations) |
| `room_closed` | 409 | The host blocked joins (`IsOpen = false`) |
| `no_room_available` | 404 | No room matches quick join and there is no `CreateIfNone` |
| `too_many_rooms` | 429 | Room creation limit exceeded, or the limit on rooms occupied by the account exceeded |
| `rate_limited` | 429 | Too many requests, or the room is locked after too many wrong passwords. Try again shortly |
| `invalid_request` | 400 | Invalid input (the reason is in the message) |
| `invalid_credentials` | 401 | The app key is not registered on the server |
| `unauthorized` | 401 | The token is not valid |
| `network_error` | 0 | Could not reach the server (address, firewall, server down, timeout) |
| `invalid_response` | 200 | The server response has an unexpected format (version mismatch and the like) |

`LobbyException.StatusCode` holds the HTTP status (0 for a network error).

### `NetworkConnectException.Code` (UDP stage)

| Code | Meaning |
|---|---|
| `InvalidTicket` | The join ticket expired or was already used |
| `RoomFull` | There was no free slot at the moment of entering over UDP |
| `RoomClosed` | The room was gone at the moment of entering over UDP |
| `ProtocolMismatch` | The client and server protocol versions differ |
| `Kicked` | A kicked account |
| `None` | The connection dropped or timed out (see the message). A blocked UDP port also ends up here |

### `ShutdownReason` (why a started session ended)

| Value | Meaning |
|---|---|
| `Requested` | The app called `Shutdown()` |
| `Disconnected` | The connection to the server was lost (network error, timeout) |
| `Kicked` | The host kicked this player |
| `ServerShutdown` | The server shut down |
| `MigrationFailed` | Could not reconnect to the new host after a host change |
| `Replaced` | Another connection with the same account (same device ID) entered this room |

## Using LobbyClient directly

`runner.Lobby` is the REST client (`LobbyClient`). You can obtain a ticket yourself and start the session with it.

```csharp
var ticket = await runner.Lobby.JoinByCodeAsync(code);   // you must already be logged in.
await runner.StartAsync(ticket);                          // within 30 seconds
```

- This path is needed with external authentication. Put the P2PNet token obtained from your own login in with `runner.Lobby.SetSession(new AuthSession { AccessToken = token, ... })`, make room requests through `runner.Lobby`, then call `StartAsync(ticket)`. Do not use the `NetworkManager` room API such as `CreateRoomAsync`, because it logs in as a guest again. The server-side setup is in [chapter 11](11-server-operations.md#external-authentication).
- A token set with `SetSession` is not refreshed automatically. When it expires you have to obtain a new one and set it again.
- The HTTP implementation is chosen with `HttpBackend` in the config ([chapter 10](10-configuration.md#server)).
