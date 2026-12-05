namespace P2PNet.Server.Udp;

/// <summary>
/// 단일 스레드용 token bucket. 초당 rate만큼 채워지고 burst까지 쌓입니다.
/// UDP 폴링 스레드에서만 쓰므로 lock이 없습니다.
/// </summary>
public sealed class TokenBucket
{
    private readonly double _ratePerSecond;
    private readonly double _burst;
    private double _tokens;
    private long _lastTimestamp;

    public TokenBucket(double ratePerSecond, double burst, long nowTimestamp)
    {
        _ratePerSecond = Math.Max(0, ratePerSecond);
        _burst = Math.Max(1, burst);
        _tokens = _burst;
        _lastTimestamp = nowTimestamp;
    }

    /// <summary>제한 없음(rate 0 이하)인지.</summary>
    public bool Unlimited => _ratePerSecond <= 0;

    /// <summary>cost만큼 토큰을 쓸 수 있으면 쓰고 true를 반환합니다.</summary>
    public bool TryConsume(double cost, long nowTimestamp)
    {
        if (Unlimited) return true;
        Refill(nowTimestamp);
        if (_tokens < cost) return false;
        _tokens -= cost;
        return true;
    }

    private void Refill(long nowTimestamp)
    {
        long elapsed = nowTimestamp - _lastTimestamp;
        if (elapsed <= 0) return;
        _lastTimestamp = nowTimestamp;
        _tokens = Math.Min(_burst, _tokens + elapsed * _ratePerSecond / System.Diagnostics.Stopwatch.Frequency);
    }
}
