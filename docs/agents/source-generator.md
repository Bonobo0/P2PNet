---
title: Source generator for [Networked] and [Rpc]
doc_id: agents.sourcegen
audience: ai-agent
layer: sourcegen
summary: The P2PNet Roslyn incremental generator - constraints (netstandard2.0, Roslyn 4.3.0, C# 9 output), what it generates for [Networked] fields and [Rpc] methods, property naming rules, supported types and wire encodings, options, diagnostics P2PN001-P2PN008, DLL deployment and .meta rules, test harness, and how to add a type or diagnostic.
keywords: [source generator, Roslyn, IIncrementalGenerator, Networked attribute, Rpc attribute, SerializeNetworked, DeserializeNetworked, generated property, partial, supported types, encoding, INetworkStruct, Min Max Precision, MaxLength, diagnostics, P2PN001, P2PN002, P2PN003, P2PN004, P2PN005, P2PN006, P2PN007, P2PN008, RpcIdOf, GeneratorHarness, Codecs, DLL, RoslynAnalyzer]
source_paths:
  - dotnet/P2PNet.SourceGen/NetworkBehaviourGenerator.cs
  - dotnet/P2PNet.SourceGen/Codecs.cs
  - dotnet/P2PNet.SourceGen/Diagnostics.cs
  - dotnet/P2PNet.SourceGen.Tests/GeneratorHarness.cs
  - dotnet/P2PNet.SourceGen.Tests/GeneratorTests.cs
  - dotnet/P2PNet.SourceGen.Tests/DiagnosticTests.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Rpc/RpcTypes.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetConversions.cs
related: [agents.unity.objects, agents.client.rpc, agents.protocol.encoding, agents.dev.recipes]
canonical_human_docs: [docs/architecture.md#75-source-generator-dotnetp2pnetsourcegen, docs/guide/05-state-and-rpc.md]
---

# Source generator for [Networked] and [Rpc]

## Generator constraints

- `IIncrementalGenerator`, netstandard2.0, Microsoft.CodeAnalysis.CSharp **4.3.0** (pinned; the version Unity can load). No newer APIs (`ForAttributeWithMetadataName` etc.).
- Generated code must compile as C# 9 (no partial properties exist, hence generated wrapper properties).
- Applies only in assemblies referencing `P2PNet.Unity` (asmdefs and Assembly-CSharp), because the DLL lives inside the `P2PNet.Unity` asmdef folder. Not applied to Protocol/Core.

## Usage example

```csharp
public partial class Player : NetworkBehaviour
{
    [Networked] private int _score;                                                 // → public int Score { get; set; }
    [Networked(Min = -50, Max = 50, Precision = 0.01f)] private Vector3 _position;  // 1 cm quantization
    [Networked(MaxLength = 24)] private string _title;
    [field: Networked] public PlayerRef Owner { get; set; }                          // auto-property supported

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RequestJump(int power, RpcInfo info) { ... }                       // call: RpcRequestJump(3)
}
```

## What is generated for [Networked]

- `SerializeNetworked(BitWriter)` / `DeserializeNetworked(BitReader)` overrides writing/reading fields **in declaration order**. That order is the behaviour's state layout. Derived behaviours write base-class fields first.
- Wrapper property: `_score`, `m_score`, `score` → `Score`. Fields already starting uppercase get no property. If the name collides with an existing member or the class name (e.g., `_stamina` in `class Stamina`), P2PN008 warning and the property is skipped (serialization still generated). (The class-name case was a real CS0542 bug found via editor compilation.)
- No dirty tracking; replication diff is by state bytes.
- Generated file name: `<Full.Type.Name>.P2PNet.g.cs`.

## What is generated for [Rpc]

- Sender `Rpc<Name>(args without RpcInfo)` calling `NetworkBehaviour.SendRpc`.
- `TryGetRpcMeta` override returning declared Sources/Targets/Channel/InvokeLocal for each RPC ID (the host uses this for permission checks).
- `InvokeRpc` override decoding args in declaration order and calling the handler, passing `RpcInfo` if declared last.
- RPC ID via `RpcIdOf` = FNV-1a 32 of `"Full.Type.Name.Method"`; must equal `RpcIds.Compute` in Protocol.

## Supported types and encodings

Used for both `[Networked]` fields and RPC arguments.

| Type | Encoding |
|---|---|
| `bool` | 1 bit |
| `byte`, `sbyte` | 8 bits |
| `short`, `int`, `long` | zigzag varint |
| `ushort`, `uint`, `ulong`, `char` | varuint |
| `float` | 32 bits, or quantized with `Min/Max/Precision` |
| `double` | 64 bits |
| `string` | UTF-8, length+1 varuint prefix, default max 256 bytes (`MaxLength`); null preserved |
| `enum` | varint/varuint by underlying type signedness |
| `Tick`, `NetworkId`, `PlayerRef` | varuint |
| `Vector3`, `NetVector3` | 3 floats or quantized |
| `Vector2`, `NetVector2` | 2 floats |
| `Quaternion`, `NetQuaternion` | smallest-three 32 bits |
| `Color` / `Color32` | 4 floats / 4 bytes |
| `Vector2Int`, `Vector3Int` | 2 / 3 varints |
| struct implementing `INetworkStruct` | user `Write(BitWriter)` / `Read(BitReader)` |

Arrays and lists are not supported; wrap multiple values in an `INetworkStruct`. Unity-type helpers come from `NetConversions`.

## [Networked] options

| Option | Types | Meaning |
|---|---|---|
| `Precision` | `float`, `Vector3`, `NetVector3` | quantization step; 0 = none |
| `Min`, `Max` | same | range; requires `Precision > 0` and `Max > Min`; values clamped |
| `MaxLength` | `string` | max UTF-8 bytes; 0 = 256 |

`(Max − Min) / Precision` must not exceed 2³². RPC string args have no `MaxLength` (256).

## Diagnostics (never change meaning of an existing ID)

| ID | Severity | Message summary | Fix |
|---|---|---|---|
| P2PN001 | error | `'X' must be declared partial` (including containing types) | add `partial` |
| P2PN002 | error | does not derive from `P2PNet.NetworkBehaviour` | use only in NetworkBehaviour subclasses |
| P2PN003 | error | `cannot be sent over the network` | use a supported type or `INetworkStruct` |
| P2PN004 | error | `[Networked] options ... are invalid` | Min/Max/Precision only on float/Vector3, Precision>0, Max>Min; MaxLength only on string |
| P2PN005 | error | `must be an instance field` | not static/readonly/const; auto-properties need a setter |
| P2PN006 | error | `RPC 'X' is invalid: ...` | void, instance, non-generic, no ref/out/in/params, RpcInfo last |
| P2PN007 | error | `RPC 'X': ...` | name starts with `Rpc`, overload, or `RpcX` member exists |
| P2PN008 | warning | `no property is generated` | name collides with member or type name |

If `RpcXxx` or generated properties seem missing: check `partial` (P2PN001), asmdef references `P2PNet.Unity`, and the DLL's `RoslynAnalyzer` label.

## DLL deployment

- `dotnet build dotnet/P2PNet.SourceGen -c Release` copies the DLL to `PKG/Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll`. Debug builds do not copy.
- The DLL is committed (Unity users don't build dotnet). Commit it together with generator source changes.
- `P2PNet.SourceGen.dll.meta` must keep the `RoslynAnalyzer` label and all platforms disabled. Never edit.
- `scripts/unity-test.sh` runs the Release build before testing.

## Generator test harness (`GeneratorHarness`)

- `GeneratorHarness.Run(source)` compiles user source plus stubs (`UnityEngine` types, `NetworkBehaviour` stub, `NetConversions` stub) as C# 9 and runs the generator. Result: `GeneratorDiagnostics`, `Errors`, `GeneratedText`, `Load()` (in-memory assembly).
- Reflection helpers read/write generated properties; `TestSerialize()` / `TestDeserialize(bytes)` round-trip.
- `DiagnosticTests`: one `[Fact]` per diagnostic; `AssertDiagnostic(result, "P2PN00x", "partial message")` also asserts a source location.
- When Unity APIs used by generated code change (`SerializeNetworked`, `DeserializeNetworked`, `SendRpc`, `TryGetRpcMeta`, `InvokeRpc`, `NetConversions`), update the stubs.
- Unity EditMode tests (`GeneratedBehaviourTests`) confirm real Unity compilation.

## Adding a new type encoding

1. `Codecs.cs` `Codec.For`: add a case (match by `SpecialType` or display name) emitting write/read snippets; extend `quantizable` if applicable; update the P2PN003 supported-types message.
2. Unity type → add helpers in `PKG/Runtime/Unity/NetConversions.cs` and matching stubs in `GeneratorHarness.Stubs`.
3. Add a field to `GeneratorTests.GameSource` `Player` and assert in `NetworkedFields_RoundTrip...`; add P2PN003/P2PN004 tests for invalid options.
4. Align non-Unity peer encodings (`CoreBot`).
5. Release build; commit the DLL.
6. Docs: `docs/architecture.md` §7.5 table, `docs/guide/05-state-and-rpc.md`, this file.

## Adding a new diagnostic

1. `Diagnostics.cs`: next ID (P2PN009 …), category `P2PNet`.
2. Report from `Analyze`/`AnalyzeField`/`AnalyzeRpc` with a real `Location`.
3. Add a `[Fact]` in `DiagnosticTests`.
4. Docs: architecture §7.5 diagnostics, guide ch.5 diagnostics table, this file.
