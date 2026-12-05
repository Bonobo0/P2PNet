# 2. Core concepts

[한국어](../ko/guide/02-concepts.md)

## Topology

```mermaid
flowchart LR
  subgraph Server["P2PNet server (Docker)"]
    REST["Lobby REST :8080<br/>login, rooms, join tickets"]
    UDP["UDP :9050<br/>control, NAT coordination, relay"]
  end
  H["Host<br/>(a player and the game authority)"]
  C1["Client A"]
  C2["Client B"]
  H <-- "control" --> UDP
  C1 <-- "control" --> UDP
  C2 <-- "control" --> UDP
  C1 <== "game data (Direct)" ==> H
  C2 <-. "game data (Relay)" .-> UDP
  UDP <-. "Relay" .-> H
```

- The **server** does not run game logic. It only handles login, room management, issuing join tickets, hole punching coordination, relay, and deciding host changes.
- The **host** is one of the players. It simulates every host-authority object and decides the final state (host-authoritative).
- A **client** exchanges game data only with the host (star topology). Clients do not talk to each other directly.
- Every peer keeps a control connection to the server. Member changes and host changes are announced over this connection.

## Rooms and players

| Term | Meaning |
|---|---|
| Room | A group of 2 to 8 people playing together. Joined with a 6-character code (for example `K663VS`). |
| Public/private | A public (`IsVisible`) room appears in the list and in quick join. A private room can only be entered by code. |
| Open/closed | New players cannot enter a closed (`IsOpen = false`) room. |
| Guest account | An account determined by the app key and device ID. The same device is the same account. |
| `PlayerRef` | The player number within the room. The server assigns it from 1 in UDP join order. 0 is `PlayerRef.None`. It is not reused while the room is alive, so a player who rejoins gets a new number. |
| Host | The first member to enter the room. When it leaves, the server picks another member as the new host. |

- An account can be in a room only once. If the same account enters again, the server disconnects the earlier connection (`ShutdownReason.Replaced`). This is why each instance uses a different device ID when you run several instances on one PC ([chapter 3](03-lobby-and-rooms.md#login-and-guest-accounts)).

## Ticks

- The game simulation advances in fixed-interval **ticks**. The default is 30 Hz (`TickRate`), and snapshots are also sent at 30 Hz by default (`SendRate`).
- The host's tick is the reference. A client runs ticks slightly ahead of the host as **prediction**, so that client input arrives at the host in time for the same tick.
- How far ahead is determined by the RTT and the input arrival margin (`InputMarginTicks`, 2 ticks by default), and it is maintained by adjusting the client clock speed within ±5%.
- The screen is drawn every frame. Rendering interpolates between ticks, so it looks smooth even at 30 Hz.
- `Tick` is an integer that increases from 1 (`runner.Tick`). The tick interval is `runner.DeltaTime` (1/TickRate).
- **Pausing**: when `runner.Paused = true`, that peer's ticks stop (simulation, physics, sending input, sending snapshots, interpolation). Network event processing and timeout checks continue, and when it is turned back on the peer resumes from that tick without catching up on the paused time. P2PNet does not replicate this value, so **every peer must turn it on and off together.** The recommended approach is for the host to write a value to the room metadata and for every peer to apply it to `Paused` every frame (metadata is delivered even while ticks are stopped and survives host migration). Unity-side presentation such as `Time.timeScale`, audio and input blocking is up to the game. Each session starts with false.

## Authority

| Authority | Meaning | Default |
|---|---|---|
| State Authority | The side that simulates the object's state and decides it | The current host |
| Input Authority | The player whose input drives the object | None (set when spawning) |

Examples:

| Object | State Authority | Input Authority |
|---|---|---|
| Player character | Host | That player |
| Ball, box, door | Host | None |
| An object a client simulates itself (for example something it is carrying) | That client (authority transferred) | That client |

The role of an object as seen from one peer:

- `HasStateAuthority`: this peer decides the state.
- `HasInputAuthority`: this peer's input drives the object.
- `IsProxy`: neither. The peer only watches someone else's object.

An object whose State Authority is "the current host" is taken over by the new host when the host changes.

## Prediction and interpolation

A client displays an object in one of two ways.

| Mode | Applies to (default) | Behaviour | Characteristics |
|---|---|---|---|
| Interpolated | Other players' objects | Shows a blend between two received snapshots | Smooth, but shows a slightly past state (2 send intervals + jitter). |
| Predicted | Objects driven by your own input | Runs `FixedUpdateNetwork` locally first | No input delay. Corrected when it differs from the host's result. |

- You can choose per object with `PredictionMode`. The default `Auto` predicts when the local player has Input Authority and interpolates otherwise.
- **Reconciliation**: when the host's authoritative state (tick S) arrives, the client compares it byte for byte with the state it predicted at tick S. If they differ, it rolls predicted objects back to the state at S and re-runs `FixedUpdateNetwork` from S+1 to the current tick with the stored inputs. `runner.IsResimulation` is true during this.
- Predicted code must therefore produce **the same result from the same state and the same input**, and one-shot effects such as sounds and particles must only be played when `runner.IsForward` is true ([chapter 6](06-input-and-prediction.md)).

## State replication and RPCs

- Object state is replicated with **snapshots**. On every send tick the host captures object state and sends only the objects that changed relative to the last snapshot the client acknowledged. Spawns and despawns are also part of the snapshot.
- A snapshot can be lost, but it always carries the latest state, so the next snapshot catches up. A player who joins late also receives the current state as is.
- An **RPC** is a one-shot event. Every RPC goes through the host, and the host checks permission to call it. A late joiner does not receive past RPCs, so results that must persist belong in state (`[Networked]`).
- Object state is the bytes of each behaviour's state concatenated in hierarchy order. Every peer must use the same build.

## Links (direct and relay)

The path for game data between a client and the host is called a **link**.

| Link | Meaning |
|---|---|
| `DirectInternal` | Direct connection within the same LAN |
| `DirectExternal` | Direct connection between public addresses through NAT hole punching |
| `Relay` | Forwarded through the server |
| `Steam` | Through Steam Datagram Relay. Only used in [Steam mode](13-steam.md), where the three above do not appear |

- On join the server gives both sides punch information and the client attempts a direct connection. If that does not succeed within `PunchTimeoutMs` (3 seconds by default), it falls back to the relay automatically.
- The host creates a relay link as soon as it accepts a participant and switches when a direct connection succeeds. If the direct connection drops, it goes back to the relay.
- Current link: `runner.Connection.Links.HostLink.Type`/`RttMs` on a client, and `runner.Room.Members[player].Link` per room member.

## Host migration

When the host leaves or loses its connection, the server picks one of the remaining members as the new host. The new host continues the game from the last state it received, and the other clients reconnect to the new host. The room code and `PlayerRef` values do not change. Details are in [chapter 9](09-host-migration.md).

## Frame loop

`NetworkManager` has execution order -1000, so it runs before other scripts. This is what happens in one frame.

```mermaid
flowchart TD
  U["NetworkManager.Update"] --> P["Process network events<br/>(apply snapshots, reconcile, run RPCs)"]
  P --> T{"Are there ticks to advance this frame?"}
  T -- "per tick" --> I["OnInput: local input"]
  I --> B["BeforeTick hooks"]
  B --> S["Physics.SyncTransforms"]
  S --> F["FixedUpdateNetwork<br/>(in NetworkId order)"]
  F --> PH["Physics.Simulate(DeltaTime)"]
  PH --> A["AfterTick hooks"]
  A --> N["Host: send snapshot / client: send input"]
  N --> T
  T -- "none" --> O["Update of other scripts"]
  O --> L["NetworkManager.LateUpdate:<br/>interpolate proxies → Render on every object"]
```

- A frame can have zero ticks or several. At most 8 ticks are caught up at once.
- `FixedUpdateNetwork` is called only on objects this peer simulates: on the host, the objects it has authority over; on a client, predicted objects and objects it has State Authority over. Interpolated objects do not receive it.
- `Render` is called every frame on every spawned object. Do visual presentation (color, animation, UI) here.
- Change game state only in `FixedUpdateNetwork`. If you change a network object's Transform in Unity's `Update`, it is reverted before the next tick ([chapter 7](07-components.md#networktransform)).
