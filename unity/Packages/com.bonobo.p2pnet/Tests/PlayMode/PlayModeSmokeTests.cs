using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    public class PlayModeSmokeTests
    {
        [UnityTest]
        public IEnumerator PlayerLoop_Runs_AndCoreIsUsable()
        {
            int startFrame = Time.frameCount;
            yield return null;
            yield return null;
            Assert.Greater(Time.frameCount, startFrame);
            Assert.AreEqual("LiteNetLib", CoreInfo.TransportName);
        }
    }
}
