using System.Diagnostics;

namespace P2PNet.Core.Tests.Infrastructure;

/// <summary>여러 클라이언트를 폴링하면서 조건이 참이 될 때까지 기다립니다. 서버는 자체 스레드에서 폴링합니다.</summary>
public static class TestLoop
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static void Until(Func<bool> condition, string description, IEnumerable<Action> pollers, TimeSpan? timeout = null)
    {
        var polls = pollers.ToArray();
        var watch = Stopwatch.StartNew();
        var limit = timeout ?? DefaultTimeout;
        while (!condition())
        {
            if (watch.Elapsed > limit) throw new TimeoutException($"timed out after {limit.TotalSeconds:0.#}s waiting for: {description}");
            foreach (var poll in polls) poll();
            Thread.Sleep(2);
        }
    }

    public static void Until(Func<bool> condition, string description, params RoomConnection[] connections) =>
        Until(condition, description, connections.Select(c => (Action)c.Poll));

    /// <summary>지정한 시간 동안 폴링만 합니다(아무 일도 일어나지 않는지 확인할 때).</summary>
    public static void For(TimeSpan duration, params RoomConnection[] connections)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < duration)
        {
            foreach (var c in connections) c.Poll();
            Thread.Sleep(2);
        }
    }
}
