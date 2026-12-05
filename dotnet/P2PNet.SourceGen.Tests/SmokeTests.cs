namespace P2PNet.SourceGen.Tests;

public class SmokeTests
{
    [Fact]
    public void GeneratorCanBeConstructed()
    {
        Assert.NotNull(new NetworkBehaviourGenerator());
    }
}
