---
title: Text and voice chat - TextChat, VoiceChat, NetworkTextChat, NetworkVoiceChat
doc_id: agents.client.chat
audience: ai-agent
layer: core
summary: Optional room chat that works in server and Steam mode without a running session - host-relayed TextChat (70) and Voice (71) extension messages on IRoomConnection, rate limits, whispers, IMA ADPCM voice codec, per-speaker VoiceStream jitter buffer, the Unity components NetworkTextChat and NetworkVoiceChat, custom codecs, tests and limits.
keywords: [chat, text chat, voice chat, VoIP, spatial voice, 3D voice, proximity chat, PlayClipAtPoint, SetSpeakerAnchor, SpeakerAnchorResolver, HearSpeakersWithoutAvatar, rolloff, whisper, TextChat, TextChatMessage, TextChatSettings, ChatSendResult, VoiceChat, VoiceChatSettings, IVoiceCodec, ImaAdpcmCodec, VoiceStream, VoiceResampler, NetworkTextChat, NetworkVoiceChat, VoiceAudioOutput, VoiceTransmitMode, push to talk, voice activity, jitter buffer, microphone, MessageType.TextChat, MessageType.Voice, 70, 71, rate limit, mute]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/TextChat.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/VoiceChat.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/VoiceCodec.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/VoiceStream.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/VoiceResampler.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Chat/NetworkTextChat.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Chat/NetworkVoiceChat.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Chat/VoiceAudioOutput.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/MessageType.cs
  - dotnet/P2PNet.Core.Tests/Chat
  - unity/Packages/com.bonobo.p2pnet/Tests/EditMode/ChatComponentTests.cs
  - unity/Packages/com.bonobo.p2pnet/Tests/PlayMode/ChatPlayModeTests.cs
related: [agents.protocol.messages, agents.client.steam, agents.client.lobby, agents.unity.components, agents.dev.testing]
canonical_human_docs: [docs/guide/14-chat.md, docs/architecture.md, docs/protocol.md]
---

# Text and voice chat - TextChat, VoiceChat, NetworkTextChat, NetworkVoiceChat

## Where chat sits

- Core classes `TextChat` and `VoiceChat` (`PKG/Runtime/Core/Chat`) send and receive directly on `IRoomConnection.Links`. They do not need `NetworkSession`, so players can talk in a lobby screen before the game starts. Works in server mode and Steam mode alike.
- Wire: `MessageType.TextChat = 70`, `MessageType.Voice = 71` (extension range). `NetworkSession` ignores unknown types, so `ProtocolInfo.Version` stays 1 and peers without chat drop the messages. Body layout: [protocol-messages.md](protocol-messages.md#extension-messages-textchat-70-voice-71), `docs/protocol.md` 6.2.
- Topology is a host star, like RPC: a client sends to the host; the host overwrites `origin` with the real sender, applies rate limits and forwards. Clients accept only from `Room.Host` with the current epoch. The host also delivers its own messages through the same path.
- Thread rule: create, call and dispose the Core classes on the thread that polls the connection (Unity main thread). `VoiceStream.Read` is the one exception: it is called from the audio thread and is lock-protected.

## Text chat (TextChat, NetworkTextChat)

- `Send(text)` to all, `Send(text, player)` whisper (host can read it). Returns `ChatSendResult`: `Sent`, `NotInRoom`, `Empty`, `RateLimited`, `UnknownTarget`, `NoLink`.
- `TextChatSettings`: `MaxTextBytes` 256, `BurstMessages` 5, `MessagesPerSecond` 1 (token bucket per sender, checked on the host and pre-checked by the sender), `EchoLocal` true (own messages raised too).
- `TextChat.Sanitize`: control chars → space, trimmed, cut at `MaxTextBytes` on a UTF-8 character boundary. Applied before send and on receive.
- Events: `MessageReceived(TextChatMessage)` (`Sender`, `Target`, `SenderName`, `Text`, `IsLocal`, `IsWhisper`), `MessageDropped(sender)`; `DroppedCount`; `Mute/Unmute/IsMuted`.
- `NetworkTextChat` (MonoBehaviour, `Add Component > P2PNet > Network Text Chat`): binds to the `NetworkManager` room connection automatically, re-raises on the main thread, `OnMessage` UnityEvent `(senderName, text)`, `SendText(string)` for UI events, `History` of the last `MaxHistory` (50), `ClearHistory()`. `Unbind` (connection ended) clears `History`.

## Voice chat (VoiceChat, NetworkVoiceChat)

- Frames are 20 ms of mono PCM16. Default codec `ImaAdpcmCodec` (id 1): 16 kHz → 320 samples → 164 bytes, about 66 kbit/s per speaker, no native plugin. Each frame decodes on its own.
- `VoiceChat.SendFrame(pcm16)` takes exactly `Codec.FrameSamples` samples. The host caps each sender at `VoiceChatSettings.MaxFramesPerSecond` (60) and forwards to everyone but the sender.
- Codec ids: 0 invalid, 1 IMA ADPCM, 128–255 app codecs (`VoiceChat.RegisterCodec`, `NetworkVoiceChat.CodecOverride`). Unknown codec → frame dropped. All players must use the same codec and sample rate.
- Receive: `VoiceChat` decodes each frame and conceals a gap of up to `VoiceChatSettings.MaxConcealedFrames` (3) missing frames with `IVoiceCodec.DecodeMissing`, then pushes PCM into one `VoiceStream` per speaker (`SpeakerAdded/SpeakerRemoved`, `Speakers`, `TryGetStream`). `VoiceStream` is a jitter buffer: starts playing after `targetFrames` (3, `NetworkVoiceChat.JitterFrames`) frames, ordered by 16-bit `sequence` (`VoiceStream.Unwrap`), late frames dropped (`LateFrames`), oldest dropped above `maxFrames` (25), a large backward jump while idle is treated as a sender restart. `Read(output, outputRate)` interpolates linearly to the audio output rate (primed with two samples so playback starts without delay). `VoiceResampler` converts microphone input to the codec rate on the send side.
- `NetworkVoiceChat`: `Microphone` capture (`CaptureEnabled`, `MicrophoneDevice`, `SampleRate` 8000/12000/16000/24000/48000), `TransmitMode` (`Always`, `PushToTalk`, `VoiceActivity` with `VoiceActivityThreshold` 0.02 RMS and `VoiceActivityHoldSeconds` 0.3), `InputGain`, `SelfMuted`, `Mute(player)`, `IsSpeaking(player)` (heard in last 0.25 s), `IsTransmitting`, `InputLevel`. Each speaker gets a child `AudioSource` (copied from `SpeakerTemplate`) whose `VoiceAudioOutput.OnAudioFilterRead` pulls from the stream; `GetSpeakerSource(player)` for 3D placement. WebGL: no microphone, playback only.
- 3D voice (`Spatial`, default true), like `AudioSource.PlayClipAtPoint`: every `LateUpdate` each speaker's `AudioSource` is moved to an anchor — `SetSpeakerAnchor(player, t)`, else `SpeakerAnchorResolver(player)`, else the first spawned `NetworkObject` with `InputAuthority == player` (`FindAvatar`, re-looked-up every `AnchorRetrySeconds` 0.5 s while missing). No anchor → `spatialBlend` 0 (2D), or muted when `HearSpeakersWithoutAvatar` is false. Without `SpeakerTemplate` the source gets `spatialBlend` 1, `Rolloff` (`Linear`), `MinDistance` 2, `MaxDistance` 30, `dopplerLevel` 0 at creation; with a template its 3D settings are used. Attenuation survives because `VoiceAudioOutput` multiplies a ones clip by the voice. `GetSpeakerAnchor(player)` reports the current anchor.
- Manager lookup (both components): `Manager` field, else `GetComponentInParent<NetworkManager>()`, else `NetworkManager.Instance` (needed when several managers run in one process, as in PlayMode tests).
- Needs `com.unity.modules.audio` (package dependency).

## Tests and verification status for chat

- dotnet `dotnet/P2PNet.Core.Tests/Chat`: `TextChatTests`, `VoiceChatTests` (routing, whispers, rate limits, sanitizing, codec round trip, jitter buffer, concealment, resampling). Run `dotnet test --filter Chat`.
- Unity EditMode `ChatComponentTests`, PlayMode `ChatPlayModeTests` (components on several `NetworkManager`s over fake Steam; 2D fallback, voice following the avatar, `SetSpeakerAnchor`, `Spatial` off, silent without avatar).
- Not verified: real microphone capture and audible playback in an editor or player; the Unity chat tests have not been run in Unity yet (compile-checked only).
- Not included: echo cancellation, noise suppression, automatic gain, end-to-end encryption (host relays and can read whispers), server-side moderation or history.

## How to add a chat feature

- New field in a chat message: it is a wire change. Update the encoder and decoder in `TextChat`/`VoiceChat`, `docs/protocol.md` 6.2 (+ `docs/ko/protocol.md`), and [protocol-messages.md](protocol-messages.md). Old peers must still parse or drop it safely.
- New codec in the package: implement `IVoiceCodec` with a fixed id below 128, register it as a built-in in `VoiceChat`, add round-trip tests in `VoiceChatTests`.
- Keep `Runtime/Core/Chat` free of `UnityEngine`; Unity-only code goes in `Runtime/Unity/Chat`.
