using P2PNet.Server.Rooms;
using P2PNet.Server.Udp;

namespace P2PNet.Server.Tests;

public class HostSelectorTests
{
    private static RoomMember Member(int id, LinkType link, int joinOrder) => new()
    {
        Player = new PlayerRef(id),
        AccountId = $"acc-{id}",
        DisplayName = $"p{id}",
        JoinOrder = joinOrder,
        Link = link,
    };

    [Fact]
    public void PrefersDirect_ThenRelay_ThenUnlinked()
    {
        var unlinked = Member(2, LinkType.None, 1);
        var relay = Member(3, LinkType.Relay, 2);
        var direct = Member(4, LinkType.DirectExternal, 3);
        Assert.Same(direct, HostSelector.Pick([unlinked, relay, direct]));
        Assert.Same(relay, HostSelector.Pick([unlinked, relay]));
        Assert.Same(unlinked, HostSelector.Pick([unlinked]));
    }

    [Fact]
    public void TiesBreak_ByJoinOrder_WhenRttUnknown()
    {
        var late = Member(5, LinkType.DirectInternal, 9);
        var early = Member(6, LinkType.DirectExternal, 4);
        Assert.Same(early, HostSelector.Pick([late, early]));
    }
}
