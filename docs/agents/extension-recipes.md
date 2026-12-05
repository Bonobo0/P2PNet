---
title: Extension recipes - step-by-step procedures for common changes
doc_id: agents.dev.recipes
audience: ai-agent
layer: dev
summary: Exact file-by-file procedures to add a control message, a game message, a Custom app message, a REST endpoint, a server setting, an auth provider, a [Networked] type encoding, a generator diagnostic, a built-in Unity component, and a NetworkConfig field, plus protocol change rules and required doc updates.
keywords: [how to add, extend, new message, control message, game message, MessageType, ControlCodec, HandleControl, OnReceived, REST endpoint, MapEndpoints, ApiError, rate limit policy, server setting, Options, IAuthProvider, codec, Codecs.cs, NetConversions, diagnostic, P2PN009, component, NetworkConfig field, protocol version, docs update]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/MessageType.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/ControlMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Room/ControlConnection.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.cs
  - server/src/P2PNet.Server/Udp/UdpServer.Membership.cs
  - server/src/P2PNet.Server/Rooms/RoomEndpoints.cs
  - server/src/P2PNet.Server/ServerComposition.cs
  - dotnet/P2PNet.SourceGen/Codecs.cs
  - dotnet/P2PNet.SourceGen/Diagnostics.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkConfig.cs
  - dotnet/P2PNet.Cli/ChatRelay.cs
related: [agents.conventions, agents.protocol.messages, agents.dev.testing, agents.sourcegen, agents.unity.components]
canonical_human_docs: [docs/dev/04-extending.md]
---

# Extension recipes - step-by-step procedures for common changes

General rule: design change → update `docs/architecture.md`; wire format change → update `docs/protocol.md`; user-visible change → `docs/guide/` + `api-reference.md`; test infra/procedure change → `docs/dev/`; and the matching `docs/agents/` file, all in the same change.

## Recipe: add a control message (client ↔ server)

1. **Type number** in `PKG/Runtime/Protocol/Messages/MessageType.cs`, respecting ranges: server→client 1–19, client→server 20–39.
2. **Message class** in `ControlMessages.cs`: implement `IControlMessage` (`MessageType Type { get; }`, `Write(BitWriter)`) and `static Read(BitReader)`. Bound strings/lists with `ProtocolLimits`.
3. **Decoder**: add a case to `ControlCodec.ReadBody`.
4. **Client**: receive in `PKG/Runtime/Core/Room/ControlConnection.cs` `Handle` switch (raise an event if needed); send with `ControlConnection.Send(message)` (channel 0, ReliableOrdered).
5. **Server**: receive in `server/src/P2PNet.Server/Udp/UdpServer.Membership.cs` `HandleControl` switch — inside the room lock, check permissions (host-only etc.), reject with `SendError(session, ServerErrorCode.X, ...)`. Send with `SendControl(peer, message, room.Epoch)` or `BroadcastLocked(room, message, except)`.
6. **Tests**: round-trip in `dotnet/P2PNet.Core.Tests/Protocol/ControlMessageTests.cs`; integration with real sockets in `Room/MembershipTests.cs`.
7. **Docs**: `docs/protocol.md` §4, [protocol-messages.md](protocol-messages.md).

## Recipe: add a game message (host ↔ client)

1. `MessageType` value ≥ 60 (below 100).
2. Body struct in `PKG/Runtime/Protocol/Messages/` (e.g., `SessionMessages.cs`).
3. Send: `new MessageHeader(type, Connection.Control.Epoch).Write(writer)` + body → `Connection.Links.Send(target, writer.AsSpan(), delivery)`. Packet ≤ `ProtocolLimits.MaxGamePacketBytes` (1000).
4. Receive: add a case in `NetworkSession.OnReceived`, **guarding the sender's role** (`when IsHost && _clients.ContainsKey(from)`, `when !IsHost && from == Connection.Room.Host`). Epoch is already checked before the switch.
5. Tests in `dotnet/P2PNet.Core.Tests/Session/`.
6. Docs: `docs/protocol.md` §6, [protocol-messages.md](protocol-messages.md).

### Alternative: game-specific data without protocol changes

Use `MessageType.Custom` (100). Example `dotnet/P2PNet.Cli/ChatRelay.cs`: send via `Links.Send`/`Broadcast`, receive via `Links.Received`, check epoch and sender yourself, and have the host overwrite the origin with the true sender when forwarding.

## Recipe: add a REST endpoint

1. In the feature folder create `MapXxxEndpoints(this IEndpointRouteBuilder app)` (model: `Rooms/RoomEndpoints.cs`).
2. Authenticated: `.RequireAuthorization().RequireRateLimiting(RateLimiting.PlayerPolicy)`. Anonymous (login-like): `RateLimiting.AuthPolicy`.
3. Caller: `user.AccountId()`, `user.DisplayName()`.
4. Errors: `ApiError.BadRequest(...)`, `NotFound(code, message)`, `Forbidden`, `Conflict` → `{"error","message"}`.
5. Map in `ServerComposition.UseP2PNetServer` after `MapRoomEndpoints()`; register services in `AddP2PNetServer`.
6. Client support: add a `LobbyClient` method (C# 9, Core JSON helpers), test in `Core.Tests/Lobby/LobbyClientTests.cs`.
7. Server tests with `TestServerFactory`.
8. Docs: `docs/protocol.md` §7, `docs/guide/11-server-operations.md` REST API, [server-rooms-and-lobby-rest.md](server-rooms-and-lobby-rest.md).

## Recipe: add a server setting

1. Options class with `public const string SectionName = "..."` and defaulted properties (or extend an existing one).
2. Register in `AddP2PNetServer`: `services.Configure<T>(builder.Configuration.GetSection(T.SectionName))`; inject `IOptions<T>`.
3. Security-relevant invalid values must **throw at startup** (like signing key and proxy addresses).
4. Docs: `docs/guide/11-server-operations.md` server settings, `.env.example` if relevant, [server-configuration-and-operations.md](server-configuration-and-operations.md).

## Recipe: add an auth provider

Implement `IAuthProvider` and register in DI → exposed as `POST /v1/auth/{Name}`. Full example: [server-auth.md](server-auth.md#adding-an-external-auth-provider-server-side). Test like `AuthTests` via `TestServerFactory.WithWebHostBuilder`.

## Recipe: add a `[Networked]` type encoding

1. `dotnet/P2PNet.SourceGen/Codecs.cs` `Codec.For`: new case (match `SpecialType` or display name), write/read snippets; widen `quantizable` if applicable; update P2PN003 message.
2. Unity type: helpers in `PKG/Runtime/Unity/NetConversions.cs` + identical-signature stubs in `GeneratorHarness.Stubs`.
3. Add a field to `GeneratorTests.GameSource` `Player`; assert in `NetworkedFields_RoundTrip...`; add P2PN003/P2PN004 tests for invalid options.
4. Match encodings in non-Unity peers (`CoreBot`).
5. `dotnet build dotnet/P2PNet.SourceGen -c Release` and **commit the DLL**; never edit `.meta`.
6. Docs: `docs/architecture.md` §7.5, `docs/guide/05-state-and-rpc.md` supported types, [source-generator.md](source-generator.md).

Constraints: netstandard2.0, Roslyn 4.3.0, no newer APIs, C# 9 output.

## Recipe: add a generator diagnostic

1. `Diagnostics.cs`: next ID (P2PN009 …), category `P2PNet`.
2. Report in `Analyze`/`AnalyzeField`/`AnalyzeRpc` with the real `Location`.
3. `[Fact]` in `DiagnosticTests`.
4. Docs: architecture §7.5, guide ch.5, [source-generator.md](source-generator.md).
5. Never reuse or redefine an existing ID.

## Recipe: add a built-in Unity component

Create in `PKG/Runtime/Unity/Components/`, inheriting `NetworkBehaviour`. Follow the checklist in [unity-builtin-components.md](unity-builtin-components.md#authoring-a-new-built-in-component-checklist). Key points: document the state layout, deterministic serialization, `[System.NonSerialized]` runtime fields, role split, `INetworkTickHooks` for Transform changes (SyncTransforms rationale in [unity-network-manager.md](unity-network-manager.md#why-physicssynctransforms-is-called-after-beforetick)), `ComparePrediction => false` for presentation, `Runner.IsForward` for one-shots, EditMode + PlayMode unit + PlayMode network tests.

## Recipe: add a NetworkConfig field

1. Field in `NetworkConfig.cs` with `[Header]`, `[Tooltip]`, `[Range]`/`[Min]`.
2. Pass into `CreateSessionSettings`/`CreateLinkSettings`/`CreateTransportSettings` if a Core setting exists; add Core `Validate` range checks.
3. Host-authoritative session value → carry in `SessionInfoMessage` (protocol change).
4. Docs: `docs/guide/10-configuration.md`, [unity-network-config.md](unity-network-config.md).

## Protocol change rules

- Any wire change (packets, control messages, REST bodies) → update `docs/protocol.md`.
- `ProtocolInfo.Version` stays 1 until first release; afterwards bump on every incompatible change. Mismatch → `ProtocolMismatch` on connect.
- Unity object state layout (behaviour order, field order) is per-game-build compatibility, separate from the protocol version.
- For rolling deploys (server first), split changes so the version doesn't bump during the compatibility window.
