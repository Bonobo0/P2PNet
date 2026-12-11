---
title: P2PNet AI-agent documentation index
doc_id: agents.index
audience: ai-agent
layer: cross-cutting
summary: Entry point and retrieval map for the English, AI-agent-oriented P2PNet documentation, split by functional responsibility.
keywords: [index, doc map, where to start, P2PNet, agent docs, RAG]
related: [agents.overview, agents.repository, agents.conventions, agents.glossary]
---

# P2PNet AI-agent documentation index

This folder (`docs/agents/`) is a retrieval-oriented restatement of the P2PNet documentation for AI coding agents. Each file covers one functional responsibility, starts with YAML front matter (`doc_id`, `layer`, `keywords`, `source_paths`, `related`), and is written so every section can be understood on its own when retrieved as a chunk.

The canonical human-facing documents are English and live in `docs/architecture.md`, `docs/protocol.md`, `docs/guide/`, and `docs/dev/`; `docs/ko/` holds their Korean translations (this folder has none). When this folder and the human-facing docs disagree, the code is the source of truth, then the human-facing docs. Update both when behavior changes (see [coding-conventions.md](coding-conventions.md#documentation-update-rules)).

## Conventions used in these documents

- Every file begins with front matter. `source_paths` lists the code files the document describes; use it to jump from a retrieved chunk to code.
- `PKG/` is shorthand for `unity/Packages/com.bonobo.p2pnet/`. Example: `PKG/Runtime/Core/Session/NetworkSession.cs`.
- "Host" means the player instance that runs authoritative simulation. "Server" means the C# lobby/relay process. They are never the same thing.
- Defaults and limits are stated with their numeric value and the setting name, so a single chunk is self-sufficient.
- Section headings name their subject explicitly (for example "Relay rate limits (server)" instead of "Limits").

## Document map

### System foundations

| File | doc_id | Read when |
|---|---|---|
| [overview.md](overview.md) | agents.overview | You need the big picture: components, topology, end-to-end flows, global invariants |
| [repository-and-build.md](repository-and-build.md) | agents.repository | You need to find files, understand assemblies, or run build/test commands |
| [coding-conventions.md](coding-conventions.md) | agents.conventions | Before writing any code: per-layer language rules, threading, allocation, docs rules |
| [glossary.md](glossary.md) | agents.glossary | A term (epoch, PlayerRef, baseline, proxy, link) is unclear |

### Server (`server/src/P2PNet.Server`)

| File | doc_id | Responsibility |
|---|---|---|
| [server-auth.md](server-auth.md) | agents.server.auth | Guest login, JWT issuance, `IAuthProvider`, app keys |
| [server-rooms-and-lobby-rest.md](server-rooms-and-lobby-rest.md) | agents.server.rooms | `RoomManager`, room rules, join tickets, REST endpoints and error codes |
| [server-udp-control-and-membership.md](server-udp-control-and-membership.md) | agents.server.udp | UDP control connection, membership, kick/replace, host selection, control rate limits |
| [server-configuration-and-operations.md](server-configuration-and-operations.md) | agents.server.ops | All server settings, reverse proxy, Docker, startup failures, logs, capacity |

### Wire protocol (`PKG/Runtime/Protocol`)

| File | doc_id | Responsibility |
|---|---|---|
| [protocol-encoding.md](protocol-encoding.md) | agents.protocol.encoding | Bit-level encoding, `BitWriter`/`BitReader`, quantization, size limits |
| [protocol-messages.md](protocol-messages.md) | agents.protocol.messages | Message header, type ranges, connect data, disconnect codes, every message body |

### Client networking (`PKG/Runtime/Core`, engine-independent)

| File | doc_id | Responsibility |
|---|---|---|
| [lobby-and-room-api.md](lobby-and-room-api.md) | agents.client.lobby | `LobbyClient`, `NetworkManager` room APIs, guest device IDs, lobby/connect errors |
| [connectivity-links-nat-relay.md](connectivity-links-nat-relay.md) | agents.client.links | `P2PTransport`, `ControlConnection`, `PeerLinkManager`, hole punching, relay fallback, network simulation |
| [session-tick-and-time-sync.md](session-tick-and-time-sync.md) | agents.client.session | `NetworkSession` lifecycle, Tick loop, handshake, clock sync, interpolation clock |
| [replication-and-snapshots.md](replication-and-snapshots.md) | agents.client.replication | Snapshot capture, delta, part splitting, reassembly, spawn/despawn via snapshots |
| [input-prediction-and-authority.md](input-prediction-and-authority.md) | agents.client.prediction | Input pipeline, client prediction, reconciliation, State Authority transfer |
| [rpc.md](rpc.md) | agents.client.rpc | RPC declaration, routing through host, permission checks, buffering, IDs |
| [scene-management.md](scene-management.md) | agents.client.scenes | Network scene loading (Core + Unity), scene objects, persistence |
| [host-migration.md](host-migration.md) | agents.client.migration | Host loss detection, new host selection, promotion, rejoin (server + Core + Unity) |
| [steam-mode.md](steam-mode.md) | agents.client.steam | Steam operating mode: Steam Lobby rooms, Steam Datagram Relay links, `IRoomConnection`, `ISteamPlatform`, host succession, invites, passwords and friends-only/private admission, Facepunch.Steamworks adapter, applying it to a game project |
| [chat.md](chat.md) | agents.client.chat | Text and voice chat: `TextChat`/`VoiceChat` extension messages (70, 71) relayed by the host, rate limits, IMA ADPCM voice, jitter buffer, `NetworkTextChat`/`NetworkVoiceChat` |

### Unity layer (`PKG/Runtime/Unity`)

| File | doc_id | Responsibility |
|---|---|---|
| [unity-network-manager.md](unity-network-manager.md) | agents.unity.manager | `NetworkManager` frame loop, session lifecycle, callbacks, physics mode, deferred disposal |
| [unity-network-objects-and-behaviours.md](unity-network-objects-and-behaviours.md) | agents.unity.objects | `NetworkObject`, `NetworkBehaviour`, state layout, prefab IDs, spawning, prediction mode |
| [unity-builtin-components.md](unity-builtin-components.md) | agents.unity.components | `NetworkTransform`, `NetworkRigidbody`, `NetworkAnimator`, `NetworkParticleSystem` |
| [unity-network-config.md](unity-network-config.md) | agents.unity.config | `NetworkConfig` fields, defaults, mapping to Core settings |
| [source-generator.md](source-generator.md) | agents.sourcegen | `[Networked]`/`[Rpc]` Roslyn generator, type encodings, diagnostics P2PN001–P2PN008, DLL deployment |

### Development workflow

| File | doc_id | Responsibility |
|---|---|---|
| [testing.md](testing.md) | agents.dev.testing | Test layers, fixtures, Unity test runner, what to run for which change |
| [extension-recipes.md](extension-recipes.md) | agents.dev.recipes | Step-by-step: add control/game message, REST endpoint, setting, auth provider, codec, diagnostic, component |
| [debugging-and-cli.md](debugging-and-cli.md) | agents.dev.debugging | Logs, statistics objects, `p2pnet-cli`, driving a running Unity editor, player builds |
| [troubleshooting.md](troubleshooting.md) | agents.dev.troubleshooting | Symptom → cause → fix tables |
| [release-and-versioning.md](release-and-versioning.md) | agents.dev.release | Version numbers, generator DLL, Docker image, release checklist, unverified areas |
| [api-quick-reference.md](api-quick-reference.md) | agents.api | Public types and members, enums, exceptions, `BitWriter`/`BitReader` methods |

## Task-oriented entry points

| Task | Start with | Then |
|---|---|---|
| Fix a bug in snapshot/delta behavior | replication-and-snapshots.md | protocol-messages.md, testing.md |
| Character jitters / mispredictions | input-prediction-and-authority.md | unity-builtin-components.md, troubleshooting.md |
| Add a new wire message | extension-recipes.md | protocol-messages.md, coding-conventions.md |
| Add a REST endpoint or server setting | extension-recipes.md | server-rooms-and-lobby-rest.md, server-configuration-and-operations.md |
| Add a `[Networked]` type | source-generator.md | extension-recipes.md |
| Joining a room fails or times out | troubleshooting.md | connectivity-links-nat-relay.md, lobby-and-room-api.md |
| Host leaves, game breaks | host-migration.md | unity-network-manager.md |
| Run without the server on Steam / Steam lobby, invite or SDR issue | steam-mode.md | lobby-and-room-api.md, host-migration.md |
| Add or debug text/voice chat | chat.md | protocol-messages.md, testing.md |
| Write a headless bot | session-tick-and-time-sync.md (Core-only usage) | repository-and-build.md, debugging-and-cli.md |
| Deploy the server | server-configuration-and-operations.md | server-auth.md |
| Run Unity tests | testing.md | repository-and-build.md |

## Verification scope (applies to every document)

Behavior described here was verified by automated tests and on: macOS, Unity 6000.6.0f1 editor, Mono-backend macOS player builds, .NET SDK 10, server and clients on the same machine (loopback).

Server mode and Steam mode were also verified in a real game project on Windows, macOS and Linux player builds and IL2CPP builds. Steam mode was verified with the in-memory fake Steam and, on real Steam, with a four-player game session including host migration and invites; the invite overlay is not verified (it did not appear with the test App ID, see steam-mode.md). Those real-Steam checks used the 0.2.x Steamworks.NET adapter; the 0.3 Facepunch.Steamworks adapter, Steam room passwords and friends-only/private admission are verified only with the fake Steam. Text and voice chat are verified by dotnet tests; microphone capture and playback in Unity are not verified. Hole punching on real NATs (direct connection) and the instance slot were verified in the same project.

Mobile (iOS/Android) is not planned. `docker build`, operation behind a real reverse proxy and loading real Build Settings scenes were verified in the same project. Not verified: the Steam invite overlay.
