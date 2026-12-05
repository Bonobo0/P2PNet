# 4. Extending

[한국어](../ko/dev/04-extending.md)

Procedures for common changes. When you change the design, update [architecture.md](../architecture.md) and the relevant user guide in the same change; when you change the wire format, update [protocol.md](../protocol.md).

## Adding a control message (client ↔ server)

1. **Type number**: add a value in `Runtime/Protocol/Messages/MessageType.cs`. Respect the ranges: server → client 1 to 19, client → server 20 to 39.
2. **Message class**: implement `IControlMessage` (`MessageType Type { get; }`, `Write(BitWriter)`) and `static Read(BitReader)` in `ControlMessages.cs`. Put limits on strings and lists (`ProtocolLimits`).
3. **Decoder**: add a case to the switch in `ControlCodec.ReadBody`.
4. **Client**:
   - Receiving: handle it in the `Handle` switch of `Runtime/Core/Room/ControlConnection.cs` and raise an event if needed.
   - Sending: `ControlConnection.Send(message)` (channel 0, ReliableOrdered).
5. **Server**:
   - Receiving: the `HandleControl` switch in `Udp/UdpServer.Membership.cs`. Handle it inside the room lock, check permissions (host-only and so on), and use `SendError(session, ServerErrorCode.X, ...)` to reject.
   - Sending: `SendControl(peer, message, room.Epoch)` or `BroadcastLocked(room, message, except)`.
6. **Tests**: a round-trip (encode → decode) test in `Core.Tests/Protocol/ControlMessageTests.cs`, and a real-socket integration test in `Core.Tests/Room/MembershipTests.cs`.
7. **Documentation**: add the body format to chapter 4 of `protocol.md`.

## Adding a game message (host ↔ client)

1. Add a value of 60 or more to `MessageType`.
2. Create the body struct in `Runtime/Protocol/Messages/` (`SessionMessages.cs` and so on).
3. Sending: `new MessageHeader(type, Connection.Control.Epoch).Write(writer)` + body → `Connection.Links.Send(target, writer.AsSpan(), delivery)`. One packet must be at most `ProtocolLimits.MaxGamePacketBytes` (1000) (room for the relay header and MTU).
4. Receiving: add a case to the switch in `NetworkSession.OnReceived` and **check the sender's role** (guards such as `when IsHost && _clients.ContainsKey(from)`, `when !IsHost && from == Connection.Room.Host`). The epoch check already happens before the switch.
5. Tests: a session test in `Core.Tests/Session/`.
6. Documentation: chapter 6 of `protocol.md`.

For game-specific data you can use `MessageType.Custom` (100) without changing the protocol. `ChatRelay.cs` in the CLI is an example (`Links.Send`/`Broadcast`, checking the epoch and sender in `Links.Received`, the host filling in the sender when forwarding).

## Adding a REST endpoint

1. Create a `MapXxxEndpoints(this IEndpointRouteBuilder app)` extension method in the feature folder (see `Rooms/RoomEndpoints.cs`).
2. Routes that need authentication: `.RequireAuthorization().RequireRateLimiting(RateLimiting.PlayerPolicy)`. Anonymous routes (login-like): `RateLimiting.AuthPolicy`.
3. Read the caller's account with `user.AccountId()` and `user.DisplayName()`.
4. Return errors with `ApiError.BadRequest(...)`, `NotFound(code, message)`, `Forbidden`, `Conflict`. The body is `{"error","message"}`.
5. Map it after `MapRoomEndpoints()` in `ServerComposition.UseP2PNetServer`, and register services in `AddP2PNetServer`.
6. If the client needs it, add a method to `LobbyClient` (C# 9, using the project's own JSON helpers). Add a test to `Core.Tests/Lobby/LobbyClientTests.cs`.
7. Tests: an endpoint test with `TestServerFactory` in `server/tests`.
8. Documentation: chapter 7 of `protocol.md`, and [REST API in chapter 11](../guide/11-server-operations.md#rest-api) of the user guide.

## Adding a server setting

1. Create an Options class (`public const string SectionName = "..."`, properties with defaults) or add to an existing one.
2. Register it in `AddP2PNetServer` with `services.Configure<T>(builder.Configuration.GetSection(T.SectionName))` and inject `IOptions<T>` where it is used.
3. If a value that affects security is wrong, **fail with an exception at startup** (as with the signing key and proxy addresses). Silently ignoring it would leave the server running in an unsafe state.
4. Documentation: [Server settings in chapter 11](../guide/11-server-operations.md#server-settings) of the user guide, and `.env.example` if needed.

## Adding an auth provider

Implement `IAuthProvider` and register it in DI, and it is exposed as `POST /v1/auth/{Name}`. An example and the client integration are in [External authentication in chapter 11](../guide/11-server-operations.md#external-authentication) of the user guide. For tests, register the provider with `TestServerFactory.WithWebHostBuilder` and call the endpoint, as `AuthTests` does.

## Adding a `[Networked]` type encoding

1. Add a case to `Codec.For` in `dotnet/P2PNet.SourceGen/Codecs.cs`. Match by `SpecialType` or display name and build the write/read code fragments. If it supports quantization, widen `quantizable`. Also update the supported-types message (P2PN003).
2. For a Unity type, add read/write helpers to `Runtime/Unity/NetConversions.cs` and add stubs with the same signatures to `GeneratorHarness.Stubs` in the generator tests.
3. Add a field to `Player` in `GeneratorTests.GameSource` and set and compare its value in `NetworkedFields_RoundTrip...`. If there are invalid options, add P2PN003/P2PN004 tests too.
4. If a non-Unity peer (`CoreBot` and the like) reads that type, match the same encoding.
5. Update the package's DLL with `dotnet build dotnet/P2PNet.SourceGen -c Release` and **commit the DLL too**. Do not touch the `.meta` (RoslynAnalyzer label, disabled on every platform).
6. Documentation: the table in `architecture.md` 7.5, and [Supported types in chapter 5](../guide/05-state-and-rpc.md#supported-types) of the user guide.

Generator constraints: netstandard2.0, pinned to Microsoft.CodeAnalysis.CSharp **4.3.0** (the version Unity can load). Do not use newer Roslyn APIs (`ForAttributeWithMetadataName` and so on). Generated code must compile as C# 9.

## Adding a diagnostic

1. Add a `DiagnosticDescriptor` with the next number (P2PN009 …) in `Diagnostics.cs`. The category is `P2PNet`.
2. Report it from `Analyze`/`AnalyzeField`/`AnalyzeRpc` with the real location (`Location`).
3. Add a `[Fact]` to `DiagnosticTests`.
4. Documentation: the diagnostics list in `architecture.md` 7.5, and [Diagnostics in chapter 5](../guide/05-state-and-rpc.md#source-generator-diagnostics) of the user guide.
5. Once used, a diagnostic ID's meaning is never changed and the ID is never reused.

## Adding a built-in component

Create it in `Runtime/Unity/Components/` by inheriting from `NetworkBehaviour`.

- Attributes: `[DisallowMultipleComponent]`, `[AddComponentMenu("P2PNet/...")]`, and `[RequireComponent(...)]` if needed.
- Write the **state layout** in the class comment (including the fields that must have the same settings on every peer).
- `WriteState`/`ReadState` must be deterministic. Same state → same bytes.
- Put `[System.NonSerialized]` on runtime state and cache fields. This prevents the editor from restoring private fields on recompile and carrying empty arrays/empty strings into play mode with domain reload off.
- Split behaviour by role:
  - Simulating peers (`Object.IsSimulated`): produce and write the state.
  - Proxies (`IsSpawned && !Object.IsSimulated`): apply the received state. Use `IInterpolatedBehaviour` if it has to look smooth.
  - Not spawned (direct `WriteState`/`ReadState` in tests): recording like the authority side and applying like a proxy on receipt makes unit testing easy (see `NetworkAnimator`).
- If you change the Transform directly on the tick path, use `INetworkTickHooks`. Why `NetworkManager.Simulate` calls `Physics.SyncTransforms()` after `BeforeTick` is explained in [architecture.md 7.1](../architecture.md#71-frame-loop).
- For presentation state, `ComparePrediction => false`; one-shot effects only when `Runner.IsForward`.
- Tests:
  - EditMode: state round trip (see `TransformComponentTests`).
  - PlayMode unit: pass state bytes directly without a network (`PresentationComponentTests`).
  - PlayMode network: Unity↔Unity with `CreatePeer` (`NetworkManagerPlayModeTests.Presentation.cs`).
- Documentation: `architecture.md` 7.4.x, [chapter 7](../guide/07-components.md) of the user guide, and the [API reference](../guide/api-reference.md).

## Adding a NetworkConfig field

1. Add the field to `NetworkConfig.cs` (`[Header]`, `[Tooltip]`, `[Range]`/`[Min]`).
2. If the Core settings (`SessionSettings`, `LinkSettings`, `TransportSettings`) have a matching field, pass it in `CreateSessionSettings`/`CreateLinkSettings`/`CreateTransportSettings` and add a range check to the Core-side `Validate`.
3. If it is a session value that must follow the host, it has to be carried in `SessionInfoMessage` (a protocol change).
4. Documentation: [chapter 10](../guide/10-configuration.md) of the user guide.

## Protocol change rules

- When you change the wire format (packets, control messages, REST bodies), update `protocol.md` too.
- `ProtocolInfo.Version` stays at 1 until the first release. After a release it is raised for every incompatible change. If the server and client versions differ, the connection is rejected with `ProtocolMismatch`.
- The Unity object state layout (behaviour order, field order) is compatibility at the level of a game build, separate from the protocol version.
