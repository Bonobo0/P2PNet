# P2PNet documentation

[한국어](ko/README.md)

P2PNet is a host-authoritative P2P multiplayer stack for Unity party games (2 to 8 players per room). The server only handles the lobby, connection coordination and relay; the game logic runs on one of the players (the host).

## Where to start

| If you are | Read first |
|---|---|
| A Unity developer adding P2PNet to a game | [Getting started](guide/01-getting-started.md) → [Core concepts](guide/02-concepts.md) → the chapters you need |
| Someone deploying and operating the server | [Server operations](guide/11-server-operations.md) |
| A Unity developer shipping on Steam without a server | [Steam mode](guide/13-steam.md) |
| Facing a problem | [Troubleshooting](guide/12-troubleshooting.md) |
| A developer changing P2PNet itself or adding features | [Development environment](dev/01-setup.md) → [Code structure](dev/02-codebase.md) → [Architecture](architecture.md) |

## User guide (`guide/`)

Usage documentation for game developers and server operators.

1. [Getting started](guide/01-getting-started.md): running the server, installing the package, building the first scene, testing with two players
2. [Core concepts](guide/02-concepts.md): topology, rooms and players, ticks, authority, prediction and interpolation, links, the frame loop
3. [Lobby and rooms](guide/03-lobby-and-rooms.md): login, room creation / join / quick join / listing, session callbacks, error handling
4. [Network objects](guide/04-network-objects.md): NetworkObject, prefab registration, spawn/despawn, changing authority
5. [State and RPCs](guide/05-state-and-rpc.md): NetworkBehaviour, `[Networked]`, `[Rpc]`, manual serialization, diagnostic codes
6. [Input and prediction](guide/06-input-and-prediction.md): defining and sending input, FixedUpdateNetwork, code that works with reconciliation
7. [Built-in components](guide/07-components.md): NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem
8. [Scene changes](guide/08-scenes.md): LoadScene, scene objects, objects that persist across scenes, custom scene loaders
9. [Host migration](guide/09-host-migration.md): what happens when the host leaves and what game code has to do
10. [Configuration reference](guide/10-configuration.md): every NetworkConfig field
11. [Server operations](guide/11-server-operations.md): Docker deployment, every server setting, security, reverse proxy, external authentication
12. [Troubleshooting](guide/12-troubleshooting.md): causes and fixes by symptom, debugging tools
13. [Steam mode](guide/13-steam.md): running on Steam lobbies and Steam Datagram Relay without a server, integration steps for a game project (Facepunch.Steamworks), passwords and friends-only rooms, invites, limitations
14. [Text and voice chat](guide/14-chat.md): NetworkTextChat, NetworkVoiceChat, whispers, push-to-talk, 3D voice, custom codecs
- [API reference](guide/api-reference.md): summary of public types and members

## Developer guide (`dev/`)

Documentation for developers contributing to the P2PNet repository. The code rules are in [AGENTS.md](../AGENTS.md).

1. [Development environment](dev/01-setup.md): required tools, build, tests, preparing a Unity project for tests
2. [Code structure](dev/02-codebase.md): repository layout, assembly relationships, file map by subsystem, the flow of one tick
3. [Testing](dev/03-testing.md): test layers, test infrastructure, the Unity test runner, test-writing patterns
4. [Extending](dev/04-extending.md): procedures for adding messages, REST endpoints, auth providers, generator types and components
5. [Debugging](dev/05-debugging.md): logs, CLI peers, network condition simulation, statistics, build verification
6. [Release](dev/06-release.md): version policy, the source generator DLL, the server image, pre-release checks

## Design documents

- [Architecture](architecture.md): design and implementation decisions per component, measurements, implementation status
- [Wire protocol](protocol.md): packet formats and REST API bodies

## AI agent documentation (`agents/`)

Documentation for AI coding agents and RAG retrieval. It is split by functional responsibility, and each file has YAML front matter (`doc_id`, `keywords`, `source_paths`, `related`). The entry point is [agents/README.md](agents/README.md). When you change behaviour, update the matching `agents/` document along with the documents above.

## Korean translations (`ko/`)

[docs/ko/](ko/README.md) mirrors this folder (except `agents/`) in Korean. When you change a document here, update its Korean counterpart in the same change.

## Verification scope

The behaviour described in the documentation was confirmed by the repository's automated tests and in the environments below.

- macOS, Unity 6000.6.0f1 editor, macOS builds with the Mono scripting backend
- .NET SDK 10, server and client on the same machine (loopback)
- A real game project: Windows, macOS and Linux player builds and IL2CPP builds, in both server mode and Steam mode. Steam mode with four players and invites
- Hole punching in real NAT environments (direct connections), instance slots (several builds running on one PC), the Docker image build, operation behind a real reverse proxy, scene changes that load Build Settings scenes
- Not confirmed:
  - The invite overlay in Steam mode (it does not appear with the test App ID, see [Steam mode](guide/13-steam.md#known-limitations-and-verification-scope))
  - The Facepunch.Steamworks adapter (0.3) against real Steam, and Steam passwords, friends-only and private rooms with real accounts (tested with a fake Steam)
  - Microphone capture and audible playback of voice chat in a real editor (tested with the Core classes and fake audio)
- There are no plans to support mobile (iOS/Android).
- The list of remaining work is in [Remaining work in the README](../README.md#remaining-work).
