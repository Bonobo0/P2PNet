# 14. 텍스트·음성 채팅

[English](../../guide/14-chat.md)

P2PNet에는 룸 안의 플레이어끼리 쓰는 텍스트 채팅과 음성 채팅이 선택 기능으로 들어 있습니다. 서버 모드와 Steam 모드 모두에서 동작하고, 세션이 없어도 됩니다(게임 시작 전 로비 화면에서도 대화할 수 있음). RPC처럼 호스트를 거칩니다. 컴포넌트를 넣지 않은 플레이어는 이 메시지를 무시합니다.

| | 텍스트 채팅 | 음성 채팅 |
|---|---|---|
| 컴포넌트 | `NetworkTextChat` | `NetworkVoiceChat` |
| Core 클래스 | `TextChat` | `VoiceChat` |
| 전송 | 신뢰성, 순서 보장 | 비신뢰성, 20 ms 프레임 |
| 보낸 사람별 제한(호스트가 확인) | 한 번에 5개, 이후 초당 1개 | 초당 60프레임 |
| 크기 | 메시지당 UTF-8 256바이트 | 말하는 사람당 약 66 kbit/s (16 kHz IMA ADPCM) |

## 텍스트 채팅

씬의 아무 오브젝트에 **Network Text Chat**(`Add Component > P2PNet > Network Text Chat`)을 붙입니다. `NetworkManager` 옆이든 다른 곳이든 됩니다. 매니저가 룸에 들어가면 스스로 붙습니다. `Manager` 필드의 `NetworkManager`를 따르고, 비어 있으면 같은 오브젝트나 부모의 매니저, 그것도 없으면 `NetworkManager.Instance`를 씁니다. `NetworkVoiceChat`도 같은 방식으로 매니저를 찾습니다.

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
            case ChatSendResult.RateLimited: ShowHint("천천히 보내세요"); break;
            case ChatSendResult.NotInRoom:   ShowHint("룸에 없음"); break;
        }
    }

    void Show(TextChatMessage m) =>
        AddLine(m.IsWhisper ? $"(귓속말) {m.SenderName}: {m.Text}" : $"{m.SenderName}: {m.Text}");
}
```

- `Send(text)`는 룸 전체에, `Send(text, player)`는 한 플레이어에게만 가는 귓속말입니다. 귓속말은 호스트가 전달하므로 호스트는 읽을 수 있습니다.
- `MessageReceived`는 메인 스레드에서 `TextChatMessage`(`Sender`, `Target`, `SenderName`, `Text`, `IsLocal`, `IsWhisper`)로 옵니다. `EchoLocal`(기본 켬)이면 자기가 보낸 메시지도 와서, 이 이벤트 하나로 채팅 기록을 채울 수 있습니다.
- `OnMessage`는 같은 내용을 UnityEvent `(보낸 사람 이름, 텍스트)`로 내서 Inspector에서 UI에 연결할 수 있습니다. UI 이벤트에서는 `SendText(string)`을 부를 수 있습니다.
- `History`는 최근 `MaxHistory`(50)개를 보관합니다. `ClearHistory()`로 비웁니다. 룸 연결이 끝날 때도 비웁니다.
- 텍스트는 보낼 때와 받을 때 정리합니다. 제어 문자는 공백으로 바꾸고, 앞뒤 공백을 자르고, `MaxTextBytes`를 넘으면 글자 경계에서 자릅니다. 남는 것이 없으면 보내지 않습니다(`Empty`).
- 호스트는 속도 제한을 넘는 메시지를 버립니다(호스트 자신 포함). 클라이언트도 자기 제한을 넘으면 `Send`가 `RateLimited`를 돌려줍니다.

`ChatSendResult`:

| 값 | 뜻 |
|---|---|
| `Sent` | 호스트에 넘김(호스트에서는 전달 완료) |
| `NotInRoom` | 룸 연결이 없음 |
| `Empty` | 정리하고 나니 남는 것이 없음 |
| `RateLimited` | 속도 제한을 넘음. 잠시 뒤 다시 보냄 |
| `UnknownTarget` | 귓속말 대상이 룸에 없음 |
| `NoLink` | 클라이언트가 아직 호스트와 연결되지 않음 |

## 음성 채팅

**Network Voice Chat**(`Add Component > P2PNet > Network Voice Chat`)을 붙입니다. 내장 Audio 모듈(`com.unity.modules.audio`, 패키지 의존성)이 필요합니다.

```csharp
voice.TransmitMode = VoiceTransmitMode.PushToTalk;
void Update() => voice.PushToTalk = Input.GetKey(KeyCode.V);

```

### 거리에 따른 음성 (3D)

음성은 기본이 3D이고 `AudioSource.PlayClipAtPoint`처럼 들립니다. 말하는 사람의 목소리가 그 플레이어 아바타 위치에서 나고, `AudioListener`(보통 카메라)와 멀어질수록 작아집니다. 따로 설정할 것은 없습니다.

- 아바타는 그 플레이어가 Input Authority를 가진, 가장 먼저 스폰된 `NetworkObject`입니다. 소리는 매 프레임 아바타를 따라가고, 아바타가 다시 스폰되면 0.5초 안에 새로 찾습니다.
- 기본 설정에서는 2 m 안에서 원래 크기로 들리고, 30 m에서 소리가 없어질 때까지 일정하게 작아집니다(`Rolloff`, `MinDistance`, `MaxDistance`).
- 아바타가 없는 사람(게임 시작 전 로비 등)은 일반 2D 음성으로 들립니다. `HearSpeakersWithoutAvatar`를 끄면 아바타가 생길 때까지 들리지 않습니다.
- 머리 뼈처럼 다른 위치에서 소리를 내려면 `SetSpeakerAnchor(player, transform)`을 부르거나, `SpeakerAnchorResolver`에 플레이어별 `Transform`을 고르는 함수를 넣습니다. 지금 소리가 나는 위치는 `GetSpeakerAnchor(player)`로 봅니다.
- 모두가 같은 크기로 들어야 하는 게임이면 `Spatial`을 끕니다.

```csharp
voice.MaxDistance = 15f;                                    // 15 m 안의 플레이어 목소리만 들림
voice.SpeakerAnchorResolver = player => FindHead(player);   // 선택: 아바타 루트 대신 머리에서 소리 냄
```

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `CaptureEnabled` | true | 마이크를 받아서 보냄. 끄면 듣기만 |
| `MicrophoneDevice` | 비어 있음 | `Microphone.devices`의 장치 이름. 비우면 시스템 기본 장치 |
| `TransmitMode` | `VoiceActivity` | `Always`, `PushToTalk`(`PushToTalk`가 true인 동안 보냄), `VoiceActivity`(소리가 기준보다 크면 보냄) |
| `VoiceActivityThreshold` | 0.02 | 말하는 것으로 보는 RMS 크기(0~1) |
| `VoiceActivityHoldSeconds` | 0.3 | 소리가 작아진 뒤에도 이만큼 더 보냄(말끝이 잘리지 않게) |
| `InputGain` | 1 | 마이크 증폭 |
| `SelfMuted` | false | 마이크는 그대로 두고 보내기만 멈춤 |
| `SampleRate` | 16000 | 8000, 12000, 16000, 24000, 48000 중 하나. 모든 플레이어가 같아야 함 |
| `Manager` | 없음 | 따를 `NetworkManager`. 비우면 같은 오브젝트나 부모의 매니저, 그다음 `NetworkManager.Instance` |
| `SpeakerTemplate` | 없음 | 말하는 사람마다 설정(믹서 그룹, 볼륨, spatial blend, 감쇠, 거리)을 복사할 `AudioSource`. 넣으면 아래 3D 항목 대신 이 설정을 씀 |
| `JitterFrames` | 3 | 재생 전에 쌓을 프레임 수(한 프레임 20 ms). 크면 네트워크 흔들림을 더 숨기지만 지연이 늘어남 |
| `MaxFramesPerSecond` | 60 | 호스트가 한 사람에게서 초당 받는 프레임 수 |
| `Spatial` | true | 목소리를 말하는 사람의 아바타 위치에서 냄(3D). 끄면 모두 2D |
| `Rolloff` | `Linear` | `MinDistance`와 `MaxDistance` 사이에서 작아지는 방식(`Logarithmic`, `Linear`) |
| `MinDistance` | 2 | 이 거리 안에서는 원래 크기 |
| `MaxDistance` | 30 | 여기서 더 작아지지 않음(`Linear`면 소리 없음) |
| `HearSpeakersWithoutAvatar` | true | 아바타가 없는 사람을 2D로 들음. 끄면 아바타가 생길 때까지 안 들림 |

- 말하는 사람마다 `AudioSource`가 달린 자식 오브젝트가 생깁니다. `SpeakerAdded`/`SpeakerRemoved`로 알 수 있고 `GetSpeakerSource(player)`로 얻습니다. 다른 `AudioSource`처럼 볼륨을 바꾸거나 믹서 그룹으로 보낼 수 있습니다. `Spatial`이 켜져 있으면 위치는 매 프레임 정해집니다. `Rolloff`, `MinDistance`, `MaxDistance`는 말하는 사람의 `AudioSource`를 만들 때 적용되고, 도플러 효과는 꺼 둡니다.
- `IsSpeaking(player)`는 그 플레이어 목소리가 최근 0.25초 안에 들렸으면 true입니다(말하는 아이콘용). 자기 상태는 `IsTransmitting`과 `InputLevel`로 봅니다.
- `Mute(player)`는 그 플레이어 소리를 재생하지 않습니다(도착하면 버림). 음소거는 룸을 바꿔도 남지만 `PlayerRef`는 그 룸 안에서만 의미가 있습니다.
- 잃어버리거나 늦은 프레임은 잠깐 메우고 버려서, 목소리가 점점 밀리지 않고 실시간에 가깝게 유지됩니다.
- 모바일: 마이크를 켜기 전에 마이크 권한을 받습니다. WebGL: Unity에 마이크가 없어서 컴포넌트가 로그를 한 번 남기고 다른 사람 소리만 재생합니다.
- 에코 제거와 잡음 제거는 들어 있지 않습니다. 헤드폰을 쓰는 것이 좋습니다.

### 다른 코덱 쓰기

내장 코덱은 IMA ADPCM입니다. 네이티브 플러그인이 필요 없고 CPU를 거의 쓰지 않으며, 말하는 사람당 약 66 kbit/s입니다. Opus 같은 다른 코덱을 쓰려면 `IVoiceCodec`(128 이상의 `Id`, 샘플레이트, 프레임 크기)을 구현해서 룸에 들어가기 전에 넣습니다.

```csharp
voice.CodecOverride = new MyOpusCodec();   // 모든 플레이어가 같은 코덱을 써야 합니다
```

## Core 클래스 직접 쓰기

컴포넌트 없이(서버 봇, CLI, 테스트) `IRoomConnection` 위에 클래스를 만들고, 연결을 폴링하는 스레드에서 부릅니다.

```csharp
var chat = new TextChat(connection);
chat.MessageReceived += m => Console.WriteLine($"{m.SenderName}: {m.Text}");
chat.Send("hello");

var voice = new VoiceChat(connection);         // ImaAdpcmCodec, 16 kHz, 20 ms
voice.SpeakerAdded += (player, stream) => { /* 오디오 스레드에서 stream.Read(buffer, outputRate) */ };
voice.SendFrame(pcm16);                        // 정확히 voice.Codec.FrameSamples개 샘플
```

연결이 끝나면 Dispose합니다. 패킷 형식은 [protocol.md 6.2](../protocol.md#62-확장-메시지-textchat-voice)에 있습니다.

## 한계

- 메시지는 호스트가 전달하고 종단 간 암호화하지 않습니다. 호스트는 귓속말을 읽을 수 있습니다.
- 서버 쪽 검열이나 채팅 기록이 없습니다. 룸 안의 플레이어만 메시지를 봅니다.
- 음성에 에코 제거, 잡음 제거, 자동 음량 조절이 없습니다.
- 자동 테스트는 Core 클래스와, 가짜 Steam 위의 컴포넌트를 다룹니다. 마이크 입력과 실제 소리 재생은 아직 실제 에디터에서 확인하지 않았습니다.
