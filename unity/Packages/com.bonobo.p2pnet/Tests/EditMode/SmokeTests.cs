using NUnit.Framework;

namespace P2PNet.Tests
{
    public class SmokeTests
    {
        [Test]
        public void ProtocolAndCoreAssembliesAreLoadable()
        {
            Assert.AreEqual(1, ProtocolInfo.Version);
            Assert.AreEqual("LiteNetLib", CoreInfo.TransportName);
            Assert.AreEqual("com.bonobo.p2pnet", P2PNetUnityInfo.PackageName);
        }
    }
}
