---
title: Protocol bit-level encoding, BitWriter/BitReader, quantization
doc_id: agents.protocol.encoding
audience: ai-agent
layer: protocol
summary: How every P2PNet packet is encoded at the bit level (LSB-first), the primitive encodings (varuint, zigzag varint, ranged, string, quantized float, smallest-three quaternion), BitWriter/BitReader usage rules, and protocol size limits.
keywords: [encoding, bit stream, BitWriter, BitReader, LSB-first, varuint, varint, zigzag, quantization, qfloat, smallest-three, quaternion, string encoding, align, ProtocolLimits, ProtocolException, Rent, Return]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Serialization/BitWriter.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Serialization/BitReader.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Serialization/Quantization.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Serialization/ProtocolException.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/MessageType.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetConversions.cs
related: [agents.protocol.messages, agents.sourcegen, agents.api]
canonical_human_docs: [docs/protocol.md#1-basic-encoding, docs/guide/api-reference.md#bitwriter--bitreader]
---

# Protocol bit-level encoding, BitWriter/BitReader, quantization

Current protocol version: `ProtocolInfo.Version = 1`. Any wire change must update `docs/protocol.md` (and this file); after the first release, incompatible changes bump the version.

## Bit order

All packets are written with `BitWriter` and read with `BitReader`. Bits are filled **LSB-first**: the low bits of each byte are written first; when a byte fills, writing continues in the next byte. Fields are not byte-aligned unless `align` is written explicitly.

## Primitive encodings

| Notation | Encoding |
|---|---|
| `bool` | 1 bit |
| `u8`, `u16`, `u32`, `u64` | fixed bit count, not aligned |
| `varuint` | 7-bit groups each with a continuation bit (0x80); each group written as 8 bits; max 10 groups |
| `varint` | zigzag `(v << 1) ^ (v >> 63)` then `varuint` |
| `ranged(min,max)` | `value - min` in `bits(max - min)` bits |
| `string(max)` | `varuint` header then UTF-8 bytes. Header 0 = null, n+1 = length n. Invalid UTF-8 rejected. `max` is a byte limit |
| `qfloat(min,max,p)` | `round((v - min) / p)` in `bits(ceil((max - min) / p))` bits. Out-of-range clamped; NaN → min |
| `quat(b)` | smallest-three: 2-bit index of largest component + the other three (sign normalized so the largest is positive) quantized over [-1/√2, 1/√2] with b bits each. Default b = 10 → 32 bits total. 2^b − 2 steps so 0 is exactly representable |
| `PlayerRef` | `varuint` (0 = None, 1..65535) |
| `Tick` | `varuint` (0 = None) |
| `align` | zero-pad to next byte boundary |

Stability fixture (test `WireFormat_IsStable`): `bits(5, 3)`, `varuint(300)`, `string("ab")` → bytes `65 15 18 08 13 03`. If this test fails, the wire format changed.

## BitWriter write methods

| Method | Size / notes |
|---|---|
| `WriteBool(bool)` | 1 bit |
| `WriteByte(byte)` | 8 bits |
| `WriteUInt16/Int16/UInt32/Int32/UInt64/Int64` | fixed |
| `WriteFloat`, `WriteDouble` | 32 / 64 bits |
| `WriteVarUInt(ulong)`, `WriteVarInt(long)` | variable length; signed uses zigzag |
| `WriteRangedInt(int value, int min, int max)` | only the bits needed for the range (clamped) |
| `WriteBits(ulong value, int bits)` | up to 64 bits |
| `WriteQuantizedFloat(value, min, max, precision)` | qfloat |
| `WriteVector2`, `WriteVector3` | 2/3 floats (`NetVector*`, or Unity types via `NetConversions`) |
| `WriteQuantizedVector3(value, min, max, precision)` | qfloat per axis |
| `WriteQuaternion(value, int bitsPerComponent = 10)` | smallest-three |
| `WriteString(string, int maxBytes = 256)` | UTF-8 with length prefix; null allowed |
| `WriteBytes(ReadOnlySpan<byte>)` | raw |
| `WriteBytesWithLength(ReadOnlySpan<byte>, int maxLength)` | varuint length + bytes |
| `WritePlayerRef(PlayerRef)` | varuint |
| `AlignToByte()` | align |

## BitReader read methods

- Mirror methods `ReadXxx` with the **same parameters** as the matching `WriteXxx` (for example `ReadQuantizedFloat(min, max, precision)` must use identical arguments).
- Unity-type variants from `NetConversions`: `ReadUnityVector3()`, `ReadUnityVector2()`, `ReadQuantizedUnityVector3(min, max, precision)`, `ReadUnityQuaternion()`.
- Bounded reads: `ReadVarUIntBounded(int max)`, `ReadVarUInt32()`, `ReadBytesWithLength(int maxLength)`.
- Others: `ReadBytes(Span<byte>)`, `SkipBytes(int)`, `ReadSlice` (zero-copy sub-reader used for per-behaviour state), `RemainingBits`, `RemainingBytes`.
- Any read past the end or over a bound throws `ProtocolException`.

## Rules for writing serialization code

- **Never trust received data.** Every count and length must be bounded with the smallest reasonable max (`maxBytes`, `maxLength`, `ReadVarUIntBounded`, constants in `ProtocolLimits`).
- On `ProtocolException` the receiver drops the whole packet; do not partially apply.
- **Determinism**: identical state must produce identical bytes. Do not write values whose encoding depends on uninitialized data, dictionary iteration order, or floating-point noise you have not quantized.
- **Allocation**: on hot paths use `var w = BitWriter.Rent(); try { ... } finally { BitWriter.Return(w); }`.
- `BitWriter`/`BitReader` are not thread-safe.
- A `BitReader` passed into callbacks (`ReadState`, `Interpolate`) is valid only during the call; do not store it.

## Protocol size limits (`ProtocolLimits`)

| Constant | Value |
|---|---|
| `MaxRoomIdBytes` | 64 |
| `MaxRoomCodeBytes` | 16 |
| `MaxRoomNameBytes` | 64 |
| `MaxDisplayNameBytes` | 64 |
| `MaxAccountIdBytes` | 128 |
| `MaxTokenBytes` | 128 |
| `MaxMembers` | 64 (wire bound for `RoomState`) |
| `MaxMetadataEntries` | 16 |
| `MaxMetadataKeyBytes` | 64 |
| `MaxMetadataValueBytes` | 256 |
| `MaxMetadataTotalBytes` | 1024 |
| `MaxErrorMessageBytes` | 256 |
| `MaxGamePacketBytes` | 1000 (fits LiteNetLib initial MTU 1024 minus headers and relay header) |
| `MinPlayersPerRoom` / `MaxPlayersPerRoom` | 2 / 8 |

Other limits enforced by codecs: object state ≤900 bytes, input ≤128 bytes per Tick, RPC args ≤900 bytes, snapshot entries ≤1024 per part, removed IDs ≤4096, snapshot parts ≤32, input entries ≤4 per packet, client object states ≤64 per packet.

## Engine-independent math types

`NetVector2`, `NetVector3`, `NetQuaternion` (`PKG/Runtime/Protocol/Math`) are used in Protocol/Core instead of Unity types. Convert with `ToUnity()` / `ToNet()` in `PKG/Runtime/Unity/NetConversions.cs`.
