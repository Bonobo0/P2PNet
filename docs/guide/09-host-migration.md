# 9. Host migration

[한국어](../ko/guide/09-host-migration.md)

The room does not end when the host leaves. The server picks one of the remaining members as the new host, and the new host continues the game from the last state it received.

## When it happens

| Situation | Detection time |
|---|---|
| The host calls `Shutdown()` | Immediately (LeaveRoom message) |
| The host process dies or its network drops | The server's UDP connection timeout (`Udp:DisconnectTimeoutMs`, 5 seconds by default) |

If the host was alone in the room, the room closes.

## Choosing the new host

These are the Server mode rules. In Steam mode the new host is decided by Steam lobby ownership being handed over ([chapter 13](13-steam.md#host-migration)). What happens afterwards and what game code has to do are the same.

The server chooses in this order.

1. Link to the previous host: Direct (likely a NAT that can be punched) → Relay → none (a member still joining, with no game state)
2. The member with the lower RTT to the server
3. The member who joined earlier

## Sequence

1. The server removes the previous host from the members (`OnPlayerLeft`), announces the new host and raises the room's epoch by 1. Every game packet from the previous epoch is dropped.
2. **The new host**:
   - Continues from the tick of the last complete snapshot, advanced by the time that has passed since then. It keeps the previous host's TickRate/SendRate.
   - Turns off prediction on every object and takes over and simulates the host-authority objects. Rigidbodies that were kinematic because they were proxies go back to their original settings and are driven by physics.
   - Despawns objects for which the previous host was the Input Authority and that have `DestroyWhenInputAuthorityLeaves` (the previous host's character).
3. **The other clients**: discard the snapshots and prediction history based on the previous host and re-establish a link to the new host (direct first, relay fallback). Objects stay on screen as they are until the new host's full snapshot arrives.
4. On every peer, every behaviour receives `AuthorityChanged()` and `OnHostMigrated(runner, becameHost)` is called.

On loopback, when the host crashed (with the server timeout set to 2 seconds) promotion of the new host took about 1.5 seconds; a normal leave was immediate.

## What survives and what is lost

| Survives | Lost |
|---|---|
| The room code, the room settings, members' `PlayerRef` values | Host-only state that is not replicated over the network (fields of the host's game scripts, timers only the host had, and so on) |
| Spawned objects and `[Networked]` state (as of the last snapshot the new host received) | The changes of the last few ticks that the new host did not receive |
| Objects a client has State Authority over | RPCs that were in transit |
| The current network scene and the scene object bindings | The previous host's character (when it has `DestroyWhenInputAuthorityLeaves`) |

- `OnSessionStarted` and `OnPlayerJoined` are not called again, so that "join" handling (spawning characters and the like) does not happen a second time on the new host.
- If the previous host comes back, it is an ordinary member with a new `PlayerRef`.

## What game code has to do

1. **Keep game state in network state.** Put the round number, time left and scores in `[Networked]` fields of a game state object placed in the scene, and the new host takes them over as they are. Store the time left as an "end tick" and the new host computes from the same reference.

```csharp
// Placed in the scene: NetworkObject + GameState
public sealed partial class GameState : NetworkBehaviour
{
    [Networked] private int _round;
    [Networked] private Tick _roundEndsAt;

    public float SecondsLeft => Runner == null ? 0f : Mathf.Max(0, _roundEndsAt - Runner.Tick) * Runner.DeltaTime;

    public override void FixedUpdateNetwork()   // called only on the host (the current host)
    {
        if (Runner.Tick >= _roundEndsAt)
        {
            Round += 1;
            RoundEndsAt = Runner.Tick + 90 * (int)Mathf.Round(1f / Runner.DeltaTime);   // 90 seconds
        }
    }
}
```

2. **Check the host role every time.** Do not cache "I am the host"; check `runner.IsHost` or `HasStateAuthority`.
3. **Redo host-only preparation in `OnHostMigrated(runner, true)`.** Rebuild caches only the host uses, and respawn characters for players who have none.

```csharp
public override void OnHostMigrated(NetworkManager runner, bool becameHost)
{
    if (!becameHost) return;
    foreach (var player in runner.Players)
    {
        bool hasAvatar = false;
        foreach (var obj in runner.SpawnedObjects)
            if (obj != null && obj.InputAuthority == player) hasAvatar = true;
        if (!hasAvatar) SpawnAvatar(runner, player);
    }
}
```

4. **Tell the UI.** Show a notice such as "The host has changed" from `OnHostMigrated`. `runner.Room.Host` gives the new host.

## Failure

- If a client cannot re-establish the session with the new host within `MigrationTimeoutSeconds` (10 seconds by default), the session ends and `OnShutdown(runner, ShutdownReason.MigrationFailed)` is called. The client also leaves the room.
- It is rare for neither a direct nor a relay link to the new host to work. The relay goes through the server, so a connection to the server is enough.

## Testing it

- Press Leave (`Shutdown`) on the host: immediate migration.
- Force-quit the host build: migration after the server timeout.
- Create the host with a CLI peer and type `/crash`: it closes the socket without notice.
- The server log shows `host migrated [Player:1] -> [Player:2] (epoch 2)`.
