namespace P2PNet.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void CoreReferencesLiteNetLib()
    {
        Assert.Equal(1, ProtocolInfo.Version);
        Assert.Equal("LiteNetLib", CoreInfo.TransportName);
    }
}
