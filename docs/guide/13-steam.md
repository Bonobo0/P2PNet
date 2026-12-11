# 13. Steam mode

[한국어](../ko/guide/13-steam.md)

Steam mode is an operating mode that runs multiplayer on Steam alone, without the P2PNet server. A room is a Steam lobby, and game data travels over Steam Datagram Relay (SDR). Sessions, objects, prediction, RPCs, scenes and host migration behave exactly as in server mode, and game code is the same.

| | Server mode (default) | Steam mode |
|---|---|---|
| Room creation/list/join | P2PNet server REST | Steam lobbies (ISteamMatchmaking) |
| Account | Guest (app key + device ID) | Steam account |
| Game data | Direct UDP connection (hole punching), server relay on failure | Steam Datagram Relay (relay sockets of ISteamNetworkingSockets) |
| Host selection | Server | Steam lobby owner |
| Invites | Sharing the room code | Steam invites, "Join Game" in the friends list, room code |
| Passwords | Checked by the server | Checked by the host |
| Requirements | P2PNet server | Facepunch.Steamworks DLLs, a running Steam client |

The mode is chosen with `NetworkConfig.Mode`. One build can use both modes, and the mode can be changed before a session starts.

## Integrating into a game project

To run an existing P2PNet game project in Steam mode, do the following in order.

### 1. Add Facepunch.Steamworks

P2PNet's Steam adapter uses [Facepunch.Steamworks](https://github.com/Facepunch/Facepunch.Steamworks). It is not a UPM package, so copy the DLLs into the project yourself.

1. Download the latest release from the [Facepunch.Steamworks releases page](https://github.com/Facepunch/Facepunch.Steamworks/releases) and copy the contents of its `Unity` folder into `Assets/Plugins/Facepunch` (any folder under `Assets` works). The folder contains `Facepunch.Steamworks.Win64.dll`, `Facepunch.Steamworks.Win32.dll`, `Facepunch.Steamworks.Posix.dll` and the native Steam libraries (`redistributable_bin`).
2. Each `Facepunch.Steamworks.*.dll` must be enabled only for its platforms: Win64 for the editor and Windows x86_64, Win32 for Windows x86, Posix for the editor and players on macOS and Linux. The release's `.meta` files already set this. If you copied the DLLs without them, set it in the Inspector as in [Facepunch's Unity instructions](https://wiki.facepunch.com/steamworks/Installing_For_Unity).
3. P2PNet's editor script sees the DLLs and adds the `P2PNET_FACEPUNCH` scripting symbol to the Standalone build target. The Steam adapter (the `P2PNet.Steam` assembly) is compiled only with this symbol, so a project without Facepunch.Steamworks keeps working in Server mode. When you remove the DLLs, the symbol is removed too. To manage the symbol yourself, add `P2PNET_NO_AUTO_DEFINE` to Scripting Define Symbols.

- Supported targets are the editor and desktop players (Windows, macOS, Linux).
- If the game already uses Steamworks.NET, remove it first. The two wrappers cannot share one process.

### 2. Update the P2PNet package

- Source package (git URL, `file:` path): just move the package to the new version.
- Binary (DLL) package: run `scripts/pack-unity-dll.sh --install <game project>` again in the P2PNet repository. The Steam adapter is installed as source in `Runtime/Steam` and compiled in the game project against the Facepunch DLL of the build target.
- Coming from 0.2.x: remove the `com.rlabrecque.steamworks.net` package and its OpenUPM scope from `Packages/manifest.json`, and remove `STEAMWORKS_NET` from Scripting Define Symbols if you added it yourself. Builds of 0.2.x and 0.3 cannot play together in Steam mode.
- If, after changing the package, a `steam_unavailable` error in Steam mode says "needs a Steam platform", the adapter was not loaded. Check that `P2PNET_FACEPUNCH` is in Scripting Define Symbols (Standalone) in Player Settings.

### 3. App ID

- Set `NetworkConfig.SteamAppId` to your Steam App ID. If you do not have one, you can develop with `480` (Spacewar, Valve's shared test App ID).
- With `SteamAppId` at 0, P2PNet reads `steam_appid.txt` in the project root (the parent folder of `Assets`) in the editor, and next to the executable in a player. Facepunch does not create this file; create it yourself if you use it.
- Outside Steam (the editor, or a development build started directly), Steam needs an App ID from one of these. A build started by Steam gets it from Steam.
- If the game initializes Steam itself (`SteamClient.Init`) before P2PNet, that App ID is used and `SteamAppId` is ignored.
- `480` is an App ID shared by every developer. P2PNet uses `NetworkConfig.AppKey` as a search namespace so that lobbies do not mix with other games'. Change `AppKey` to a value unique to your game.

### 4. Configuration

In the `NetworkConfig` asset, change `Mode` to `Steam` and set `AppKey`. This can also be done from code.

```csharp
var config = Instantiate(runner.Config);
config.Mode = NetworkMode.Steam;
config.AppKey = "my-game";
config.SteamAppId = 480;
runner.Config = config;        // only before the session starts
```

The fields not used in Steam mode are listed [below](#configuration-fields).

### 5. What to change in code

The room API (`CreateRoomAsync`, `JoinRoomAsync(code)`, `QuickJoinAsync`, `ListRoomsAsync`, `Shutdown`, `SetRoomProperties`, `Kick`) and the callbacks are used as they are. Only check the following.

| Item | Details |
|---|---|
| Type of `runner.Connection` | Changed from `RoomConnection` to `IRoomConnection`. `Connection.Room`, `Connection.Links.HostLink` and `Connection.Links.SimulatedDrops` work as before. Server-only information (`Control.State`, `Control.ServerRttMs`, `Transport`) is read through `runner.ServerConnection` (null in Steam mode) |
| `LinkType` | `LinkType.Steam` was added. Add the case to UI code that `switch`es on `LinkType` |
| Password | Works as in server mode (`CreateRoomOptions.Password`, the `password` of `JoinRoomAsync`). The host checks it ([Passwords and friends-only rooms](#passwords-and-friends-only-rooms)) |
| Display name, device ID | The Steam persona name and Steam account are used. `runner.DisplayName`, `runner.DeviceId` and `DefaultDisplayName` are not used |
| Joining from the room list | `runner.JoinRoomAsync(room)` (the overload taking a `RoomSummary`) works in both modes |
| Invite UI | Add a button for `runner.OpenSteamInviteDialog()` ([Invites](#invites)) |
| Your own Steam initialization | If the game already calls `SteamClient.Init`, P2PNet uses it as is and does not shut Steam down on exit. Make sure the game's initialization runs before P2PNet. If it is not initialized, P2PNet does it with `SteamAppId` |

### 6. Checking it

- One PC has one Steam account, so on your own you can only check room creation, the room list and playing as host.
- To see joining, invites and host changes you need **two Steam accounts and two PCs**. To use invites the two accounts must be Steam friends.
- With your own App ID, both accounts must own the app. `480` can be used by every account.

## Creating and joining rooms

```csharp
await runner.CreateRoomAsync(new CreateRoomOptions
{
    Name = "Friday party",
    MaxPlayers = 4,
    SteamLobbyType = SteamLobbyType.Public,     // default
    Password = "rabbit",                        // optional
    Metadata = new Dictionary<string, string> { ["mode"] = "race" },
});
string code = runner.Room.Code;       // 6-character code, same format as server mode
ulong lobby = runner.SteamLobbyId;    // Steam lobby ID

await runner.JoinRoomAsync("K663VS");             // join by code
await runner.JoinRoomAsync("K663VS", "rabbit");   // with a password
await runner.JoinSteamLobbyAsync(lobbyId);        // join by lobby ID (invite, friends list)
var friends = await runner.ListSteamFriendRoomsAsync(); // rooms your Steam friends are in
await runner.QuickJoinAsync(options);             // quick join
var page = await runner.ListRoomsAsync(query);    // public room list
```

`SteamLobbyType`:

| Value | List / quick join | Join by code | Join from friends list | Invite |
|---|---|---|---|---|
| `Public` (default) | Listed when `IsVisible` is true | Yes | Yes | Yes |
| `Invisible` | Listed when `IsVisible` is true | Yes | Not visible | Yes |
| `FriendsOnly` | Not listed | **No** | Yes | Yes |
| `Private` | Not listed | **No** | No | Yes |

`FriendsOnly` and `Private` are also enforced by the host: in a `FriendsOnly` room only Steam friends of the host or of a member can join, and in a `Private` room only invited players can (see below).

- Joining by room code is implemented with a Steam lobby search, so `FriendsOnly` and `Private` lobbies, which do not appear in searches, cannot be found by code (`room_not_found`).
- A `Public` lobby with `IsVisible = false` does not appear in the list or quick join but can be entered by code. This matches a private room in server mode.
- With `IsOpen = false` (or `runner.SetRoomProperties(isOpen: false)`) the Steam lobby blocks joins. Invited people cannot enter either (`room_closed`).
- `MaxPlayers` is 2 to 8. Metadata limits are the same as server mode (16 entries, keys 64 bytes, values 256 bytes, 1024 bytes total).
- The room list is the result of a single Steam search (50 at most). `page.Total` is the number found, and anything beyond `Offset + Limit` of 50 is not returned. The search range is set with `SteamLobbyDistance`; joining by code always searches worldwide.
- Only rooms with the same `AppKey` and the same protocol version are listed and can be joined.
- `ListSteamFriendRoomsAsync()` lists the rooms of friends who are playing the same game (same `AppKey` and version, open, not full). It includes `FriendsOnly` rooms and hidden `Public` rooms, but not `Private` ones. Join one with `runner.JoinRoomAsync(room)`.

## Passwords and friends-only rooms

The Steam lobby lets anyone with the lobby ID in, so the host checks every new member before it gets a player number and game data. Game code sees the same results as server mode.

```csharp
// Host
await runner.CreateRoomAsync(new CreateRoomOptions { Password = "rabbit", SteamLobbyType = SteamLobbyType.FriendsOnly });
runner.SetSteamLobbyType(SteamLobbyType.Private);   // change during play (host only)

// Joining side
try { await runner.JoinSteamLobbyAsync(lobbyId, "rabbit"); }
catch (LobbyException e) when (e.ErrorCode == "wrong_password") { AskAgain(); }
```

- Password: 1 to 64 characters. `Room.HasPassword` is true. A wrong or missing password fails with `wrong_password`. After 5 wrong attempts in a row the room refuses passwords for 10 seconds, doubling up to 300 seconds (`rate_limited`), as on the server.
- Invites and joining from the friends list still need the password. Pass it to `JoinSteamLobbyAsync(lobbyId, password)`; the automatic join of `SteamAutoJoinInvites` has no password and fails with `wrong_password` (`OnConnectFailed`). For password rooms, turn auto-join off and ask for the password in `SteamJoinRequested`.
- `FriendsOnly`: a player who is not a Steam friend of the host or of any member fails with `friends_only`.
- `Private`: a player who was not invited fails with `invite_only`. In practice the host admits players who are a Steam friend of the host or of a member, because Steam invites come from friends.
- `SetSteamLobbyType` applies to players who join afterwards. Members who are already in stay.
- The host waits up to 5 seconds for the joining side's proof. After a host change the new host keeps checking.
- The password is never stored in the lobby. Lobby data holds a salt, and the joining side proves it knows the password. Everyone in the lobby can read that proof, so someone in the lobby can try to guess a short or common password offline. Use a password that is not a common word when that matters.

## Invites

```csharp
runner.OpenSteamInviteDialog();           // the friend invite dialog of the Steam overlay. false if it cannot be opened
runner.InviteSteamFriend(steamId);        // send an invite to a specific friend
runner.SteamJoinRequested += lobbyId => ShowJoiningScreen();   // when you want the UI to know an invite was accepted
```

- When a friend accepts an invite or presses "Join Game" in the friends list, that friend's game receives `SteamJoinRequested`. With `SteamAutoJoinInvites` (on by default) it then joins that room automatically, leaving any other room it was in first (`OnShutdown(Requested)`).
- With auto-join off, only the event is raised and the game calls `runner.JoinSteamLobbyAsync(lobbyId)` itself.
- When an invite is accepted while the game is not running, Steam launches the game with the argument `+connect_lobby <lobby ID>`. P2PNet handles this the same way (builds only).
- Receiving invite acceptance requires a `NetworkManager` with `Mode = Steam` in the scene. The `NetworkManager` processes Steam callbacks even when there is no session.
- The Steam overlay does not appear in the editor. Check the invite dialog in a build.
- If auto-join fails, `OnConnectFailed` is raised and a warning is logged.

## Inside a room

`runner.Room`, `OnPlayerJoined`/`OnPlayerLeft`, `SetRoomProperties` and `Kick` are the same as server mode. Only the differences are listed.

| Item | Steam mode |
|---|---|
| `Room.RoomId` | The Steam lobby ID (decimal string) |
| `MemberInfo.AccountId` | SteamID64 (decimal string). Also available with `runner.TryGetSteamId(player, out id)` |
| `MemberInfo.DisplayName` | The Steam persona name. It can be empty briefly if Steam has not provided it yet |
| `MemberInfo.Link` | `LinkType.Steam` for members that have started exchanging game data with the host, `None` before that |
| `Room.HasPassword` | True when the room was created with a password |
| `runner.Connection.Links.HostLink` | `Type` is `LinkType.Steam`, `RttMs` is the latency measured by Steam |

- **Kick**: `runner.Kick(player)` removes that member from the room and puts it on the kick list. The kicked side receives `OnShutdown(Kicked)`, and the same account cannot enter that room again (`banned`). The list holds the most recent 64 and survives host changes.
- Steam lobbies have no way to forcibly remove a member. The kicked client leaves the lobby itself, so a tampered client can keep occupying one lobby slot. Even so, it does not get a player number and cannot exchange game data.
- If the same Steam account leaves and comes back, it gets a new `PlayerRef`.

## Host migration

What game code has to do is the same as [chapter 9](09-host-migration.md). Only how the new host is chosen differs.

| Situation | New host |
|---|---|
| The host leaves with `Shutdown()` | Among the members that were exchanging game data with the host, the one with the lowest latency to the host |
| The host crashes or loses its connection | Steam hands lobby ownership to one of the remaining members. If that member is still joining and has no game state, it hands ownership on to a member that has game state |

- In the crash case, ownership is handed over only once Steam removes the disconnected host from the lobby. Steam decides this time, and the game is frozen meanwhile.
- If the connection to the host does not come back for `SteamHostTimeoutSeconds` (30 seconds by default) and ownership is not handed over either, the session ends with `OnShutdown(Disconnected)`.
- If the session cannot be re-established with the new host after ownership is handed over, it ends with `OnShutdown(MigrationFailed)` after `MigrationTimeoutSeconds`, as in server mode.

## Configuration fields

| Field | Default | Meaning |
|---|---|---|
| `Mode` | `Server` | Change to `Steam` for Steam mode |
| `AppKey` | `dev-app-key` | Room search namespace. Only rooms created with the same value appear in the list / join by code / quick join |
| `SteamLobbyDistance` | `Default` | Search distance for the room list and quick join (`Close`, `Default`, `Far`, `Worldwide`) |
| `SteamAutoJoinInvites` | true | Join automatically when an invite is accepted |
| `SteamAppId` | 0 | Steam App ID. 0 uses `steam_appid.txt`. Ignored if the game initialized Steam itself |
| `SteamChannel` | 17 | The virtual port of the Steam relay socket that carries game data. If the game opens its own relay socket on the same virtual port, change it. Every peer must use the same value |
| `SteamHostTimeoutSeconds` | 30 (minimum 5) | How long to wait for recovery or a host change after the connection to the host is lost |

Shared fields used in Steam mode: `RequestTimeoutSeconds` (timeout of a single Steam request), `ConnectTimeoutSeconds`, all of Session, Simulation, Prefabs, Debug (`Simulated*` applies to Steam links too).

Fields not used in Steam mode: `ServerUrl`, `HttpBackend`, `DefaultDisplayName`, `ForceRelay`, `PunchTimeoutMs`, `DisconnectTimeoutMs`, `LocalPort`.

## Errors

Steam mode also throws `LobbyException` and `NetworkConnectException`. The codes use the same names as server mode, with the following additions.

| `LobbyException.ErrorCode` | Meaning |
|---|---|
| `steam_unavailable` | The Steam client is not running or not logged in, there is no App ID (`SteamAppId` or `steam_appid.txt`), or the Facepunch.Steamworks adapter is not in the project (the reason is in the message) |
| `wrong_password` | The password is wrong or missing |
| `friends_only` | The room is `FriendsOnly` and you are not a friend of the host or a member |
| `invite_only` | The room is `Private` and you were not invited |
| `steam_error` | Steam rejected the request |
| `protocol_mismatch` | The room's P2PNet protocol version differs (a build of another version) |
| `room_not_found` | Nonexistent code, a lobby that is already gone, a lobby type that is not searchable, a lobby with a different `AppKey` |
| `room_full`, `room_closed`, `banned`, `rate_limited`, `no_room_available`, `invalid_request` | Same meaning as server mode (`rate_limited` also means too many wrong passwords) |
| `network_error` | The Steam backend could not be reached or did not respond within `RequestTimeoutSeconds` |

- In this mode `StatusCode` is informational only. Branch on `ErrorCode`.
- Steam may be started later. While it is unavailable, initialization is retried every 2 seconds.

## Direct control

- `runner.SteamLobby` (`SteamLobbyClient`): make lobby requests yourself and start the session with `runner.StartAsync(ticket)` (`SteamRoomTicket`). If you obtained a ticket but are not going to start a session, leave the lobby with `SteamLobby.Abandon(ticket)`.
- `runner.SteamConnection` (`SteamRoomConnection`): the Steam connection of the current room. null in Server mode.
- `runner.SteamPlatform` (`ISteamPlatform`): the interface for the Steam features P2PNet uses. To use a Steam wrapper other than Facepunch.Steamworks, implement this interface and assign it. It is in the `P2PNet.Core` assembly.
- `FacepunchSteamPlatform.Shared`: the default implementation. `FacepunchSteamPlatform.AppId` overrides `SteamAppId`. It is in the `P2PNet.Steam` assembly, which is not auto-referenced, so to use it directly add a `P2PNet.Steam` reference to your asmdef. This is rarely needed.

## Known limitations and verification scope

- Supported platforms are the desktops Facepunch.Steamworks supports (Windows, macOS, Linux) and the editor.
- You cannot test with two instances on one PC (same Steam account).
- Steam messages come in two kinds, reliable and unreliable. These two are enough for the delivery methods P2PNet uses internally.
- 0.2.x builds (Steamworks.NET) and 0.3 builds cannot be in the same room.
- Automated tests use an in-memory fake Steam (lobbies, membership, kicks, host changes, sessions).
- Passwords, friends-only and private rooms are tested with the fake Steam. They have not yet been checked with real Steam accounts.
- The checks below with real Steam were done with the 0.2.x Steamworks.NET adapter. The Facepunch.Steamworks adapter was type-checked against Facepunch.Steamworks but has not been run against real Steam yet.
- With real Steam, initialization, lobby creation, publishing room info, changing room properties, search, a host session and leaving the lobby were confirmed in the macOS editor with one account (App ID 480).
- In a real game project, joining with four different accounts, sending and receiving game data over SDR, and host changes (migration) were confirmed. It worked in Windows, macOS and Linux player builds and in IL2CPP builds.
- Invites were also confirmed to work in a real game project.
- **Not confirmed**: the invite overlay (it did not appear with the test App ID). Check it yourself with a release App ID.
