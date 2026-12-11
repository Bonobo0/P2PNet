# 14. Text and voice chat

[한국어](../ko/guide/14-chat.md)

P2PNet has optional text chat and voice chat for the players in a room. They work in both server mode and Steam mode, do not need a running session (players can talk in the lobby screen before the game starts), and go through the host like RPCs. Players that do not add the components ignore the messages.

| | Text chat | Voice chat |
|---|---|---|
| Component | `NetworkTextChat` | `NetworkVoiceChat` |
| Core class | `TextChat` | `VoiceChat` |
| Delivery | Reliable, in order | Unreliable, 20 ms frames |
| Limit per sender (checked by the host) | 5 messages in a burst, then 1 per second | 60 frames per second |
| Size | 256 UTF-8 bytes per message | About 66 kbit/s per speaker (16 kHz IMA ADPCM) |

## Text chat

Add **Network Text Chat** (`Add Component > P2PNet > Network Text Chat`) to any object in the scene, next to the `NetworkManager` or elsewhere. It attaches itself when the manager joins a room. It follows the `NetworkManager` in its `Manager` field, or else one on the same object or a parent, or else `NetworkManager.Instance`. `NetworkVoiceChat` finds its manager the same way.

```csharp
public class ChatPanel : MonoBehaviour
{
    [SerializeField] NetworkTextChat chat;

    void OnEnable()  => chat.MessageReceived += Show;
    void OnDisable() => chat.MessageReceived -= Show;

    public void OnSubmit(string text)
    {
        switch (chat.Send(text))
        {
            case ChatSendResult.RateLimited: ShowHint("Slow down"); break;
            case ChatSendResult.NotInRoom:   ShowHint("Not in a room"); break;
        }
    }

    void Show(TextChatMessage m) =>
        AddLine(m.IsWhisper ? $"(whisper) {m.SenderName}: {m.Text}" : $"{m.SenderName}: {m.Text}");
}
```

- `Send(text)` sends to everyone in the room. `Send(text, player)` is a whisper to one player. The host relays whispers, so the host can read them.
- `MessageReceived` is raised on the main thread with a `TextChatMessage` (`Sender`, `Target`, `SenderName`, `Text`, `IsLocal`, `IsWhisper`). With `EchoLocal` (on by default) your own messages are raised too, so the chat log can be filled from this one event.
- `OnMessage` is the same as a UnityEvent `(sender name, text)` for wiring UI in the Inspector. `SendText(string)` can be called from a UI event.
- `History` keeps the last `MaxHistory` (50) messages. `ClearHistory()` empties it. It is also cleared when the room connection ends.
- Text is cleaned before it is sent and again when it is received: control characters become spaces, leading and trailing spaces are removed, and text longer than `MaxTextBytes` is cut at a character boundary. An empty result is not sent (`Empty`).
- The host drops messages beyond the rate limit from any sender, including itself. A client sees `RateLimited` from `Send` when it goes over its own limit.

`ChatSendResult`:

| Value | Meaning |
|---|---|
| `Sent` | Handed to the host (or delivered, on the host) |
| `NotInRoom` | No room connection |
| `Empty` | Nothing left after cleaning |
| `RateLimited` | Over the rate limit; try again later |
| `UnknownTarget` | The whisper target is not in the room |
| `NoLink` | The client has no link to the host yet |

## Voice chat

Add **Network Voice Chat** (`Add Component > P2PNet > Network Voice Chat`). It needs the built-in Audio module (`com.unity.modules.audio`, a dependency of the package).

```csharp
voice.TransmitMode = VoiceTransmitMode.PushToTalk;
void Update() => voice.PushToTalk = Input.GetKey(KeyCode.V);

```

### Voice by distance (3D)

Voice is 3D by default, like `AudioSource.PlayClipAtPoint`. Each speaker's voice plays from that player's avatar and gets quieter with the distance to the `AudioListener` (usually on the camera). Nothing needs to be set up for this.

- The avatar is the first spawned `NetworkObject` whose Input Authority is that player. The voice follows it every frame, and a respawned avatar is found again within half a second.
- With the default settings the voice is at full volume within 2 m and fades out linearly to silence at 30 m (`Rolloff`, `MinDistance`, `MaxDistance`).
- A speaker with no avatar, such as in the lobby before the game starts, is heard as normal 2D voice. Turn off `HearSpeakersWithoutAvatar` to keep them silent until they have one.
- To play the voice from another point, such as the head bone, call `SetSpeakerAnchor(player, transform)`, or set `SpeakerAnchorResolver` to pick a `Transform` for any player. `GetSpeakerAnchor(player)` shows where a voice is playing from.
- Turn off `Spatial` for a game where everyone hears everyone at the same volume.

```csharp
voice.MaxDistance = 15f;                                    // hear players up to 15 m away
voice.SpeakerAnchorResolver = player => FindHead(player);   // optional: play from the head, not the avatar root
```

| Field | Default | Meaning |
|---|---|---|
| `CaptureEnabled` | true | Capture and send the microphone. Off = listen only |
| `MicrophoneDevice` | empty | Device name from `Microphone.devices`. Empty = system default |
| `TransmitMode` | `VoiceActivity` | `Always`, `PushToTalk` (send while `PushToTalk` is true), `VoiceActivity` (send while the level is above the threshold) |
| `VoiceActivityThreshold` | 0.02 | RMS level (0 to 1) that counts as speaking |
| `VoiceActivityHoldSeconds` | 0.3 | Keep sending this long after the level drops, so word endings are not cut |
| `InputGain` | 1 | Microphone gain |
| `SelfMuted` | false | Stop sending without releasing the microphone |
| `SampleRate` | 16000 | 8000, 12000, 16000, 24000 or 48000. Every player must use the same value |
| `Manager` | none | `NetworkManager` to follow. Empty = one on this object or a parent, then `NetworkManager.Instance` |
| `SpeakerTemplate` | none | An `AudioSource` whose settings (mixer group, volume, spatial blend, rolloff, distances) each speaker copies. When set, its 3D settings are used instead of the fields below |
| `JitterFrames` | 3 | Frames (20 ms each) to buffer before playing. Higher hides network jitter but adds delay |
| `MaxFramesPerSecond` | 60 | Frames the host accepts from one sender per second |
| `Spatial` | true | Play each voice at the speaker's avatar (3D). Off = every voice is 2D |
| `Rolloff` | `Linear` | How the voice fades between `MinDistance` and `MaxDistance` (`Logarithmic`, `Linear`) |
| `MinDistance` | 2 | Full volume within this distance |
| `MaxDistance` | 30 | The voice stops fading here (silent with `Linear`) |
| `HearSpeakersWithoutAvatar` | true | Hear speakers with no avatar as 2D. Off = silent until they have one |

- Each speaker gets a child object with an `AudioSource`. `SpeakerAdded`/`SpeakerRemoved` tell you when, and `GetSpeakerSource(player)` returns it. Change its volume or route it to a mixer group as with any `AudioSource`. Its position is set every frame while `Spatial` is on. `Rolloff`, `MinDistance` and `MaxDistance` are applied when a speaker's `AudioSource` is created, and Doppler is turned off on it.
- `IsSpeaking(player)` is true while that player's voice has been heard in the last 0.25 seconds, for a speaking icon. `IsTransmitting` and `InputLevel` show your own state.
- `Mute(player)` stops playing that player (their frames are dropped on arrival). Mutes stay set when you change rooms, but a `PlayerRef` is only valid in its room.
- Lost or late frames are filled in briefly and then dropped, so voice stays close to real time instead of drifting behind.
- Mobile: request microphone permission before enabling capture. WebGL: Unity has no microphone there, so the component logs once and only plays others.
- Echo cancellation and noise suppression are not included. Players should use headphones.

### Using another codec

The built-in codec is IMA ADPCM: no native plugin, very low CPU, about 66 kbit/s per speaker. To use Opus or another codec, implement `IVoiceCodec` (with an `Id` of 128 or more, its sample rate and frame size) and set it before joining a room:

```csharp
voice.CodecOverride = new MyOpusCodec();   // every player must use the same codec
```

## Using the Core classes directly

Without the components (a server bot, a CLI, tests), create the classes on an `IRoomConnection` and call them from the thread that polls the connection:

```csharp
var chat = new TextChat(connection);
chat.MessageReceived += m => Console.WriteLine($"{m.SenderName}: {m.Text}");
chat.Send("hello");

var voice = new VoiceChat(connection);         // ImaAdpcmCodec, 16 kHz, 20 ms
voice.SpeakerAdded += (player, stream) => { /* stream.Read(buffer, outputRate) from your audio thread */ };
voice.SendFrame(pcm16);                        // exactly voice.Codec.FrameSamples samples
```

Dispose them when the connection ends. The wire format is in [protocol.md 6.2](../protocol.md#62-extension-messages-textchat-voice).

## Limitations

- Messages are relayed by the host and are not end-to-end encrypted. The host can read whispers.
- There is no server-side moderation or chat history; only the players in the room see messages.
- Voice has no echo cancellation, noise suppression or automatic gain.
- Automated tests cover the Core classes and the components with a fake Steam. Microphone capture and audible playback have not been checked in a real editor yet.
