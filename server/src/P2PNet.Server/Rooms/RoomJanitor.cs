using Microsoft.Extensions.Options;

namespace P2PNet.Server.Rooms;

/// <summary>만료된 티켓과 버려진 룸을 주기적으로 정리합니다.</summary>
public sealed class RoomJanitor(RoomManager rooms, IOptions<RoomOptions> options, ILogger<RoomJanitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.CleanupIntervalSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                rooms.Cleanup();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Room cleanup failed");
            }
        }
    }
}
