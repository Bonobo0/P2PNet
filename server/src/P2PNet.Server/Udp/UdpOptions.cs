namespace P2PNet.Server.Udp;

/// <summary>UDP 서비스 설정. 섹션 이름은 "Udp"입니다.</summary>
public sealed class UdpOptions
{
    public const string SectionName = "Udp";

    /// <summary>바인딩 포트. 0이면 OS가 빈 포트를 고릅니다(테스트용).</summary>
    public int Port { get; set; } = 9050;

    /// <summary>
    /// 클라이언트에게 알려줄 UDP 호스트 이름/주소. 비우면 REST 요청의 Host 헤더에 있는 호스트를 씁니다.
    /// 컨테이너/로드밸런서 뒤에서는 외부에서 보이는 주소를 지정해야 합니다.
    /// </summary>
    public string? PublicHost { get; set; }

    /// <summary>클라이언트에게 알려줄 UDP 포트. 0이면 실제 바인딩 포트를 씁니다(포트 매핑이 다를 때 지정).</summary>
    public int PublicPort { get; set; }

    /// <summary>제어 연결 끊김 판정 시간(ms).</summary>
    public int DisconnectTimeoutMs { get; set; } = 5000;

    /// <summary>폴링 루프 주기(ms).</summary>
    public int PollIntervalMs { get; set; } = 5;

    /// <summary>피어별 제어 메시지 허용량(초당). 버스트는 2배까지 허용합니다.</summary>
    public int ControlMessagesPerSecond { get; set; } = 30;

    /// <summary>
    /// 피어가 Relay로 보낼 수 있는 바이트(초당). 호스트는 모든 클라이언트에게 스냅샷을 보내므로 가장 많이 씁니다
    /// (8인 룸, 30Hz, 클라이언트당 ~1KB 스냅샷 ≈ 210KB/s). 0이면 제한 없음. 버스트는 1초 분량입니다.
    /// </summary>
    public int RelayBytesPerSecondPerPeer { get; set; } = 256 * 1024;

    /// <summary>피어가 Relay로 보낼 수 있는 패킷 수(초당). 0이면 제한 없음.</summary>
    public int RelayPacketsPerSecondPerPeer { get; set; } = 600;

    /// <summary>룸 전체 Relay 바이트(초당) 상한. 0이면 제한 없음.</summary>
    public int RelayBytesPerSecondPerRoom { get; set; } = 512 * 1024;
}

/// <summary>REST 응답에 넣는 UDP 엔드포인트. UDP 서비스가 바인딩한 뒤 실제 포트를 채웁니다.</summary>
public sealed class UdpEndpointInfo
{
    private readonly UdpOptions _options;
    private volatile int _boundPort;

    public UdpEndpointInfo(Microsoft.Extensions.Options.IOptions<UdpOptions> options)
    {
        _options = options.Value;
        _boundPort = _options.Port;
    }

    public void SetBoundPort(int port) => _boundPort = port;

    public int BoundPort => _boundPort;

    public int PublicPort => _options.PublicPort > 0 ? _options.PublicPort : _boundPort;

    public string ResolveHost(HttpContext context) =>
        !string.IsNullOrWhiteSpace(_options.PublicHost) ? _options.PublicHost! : context.Request.Host.Host;
}
