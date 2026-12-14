using MXR.SDK.Protocol;

using Newtonsoft.Json;

using NUnit.Framework;

namespace MXR.SDK.Protocol.Tests {
    public class CommandPayloadTests {
        [Test]
        public void PackageNamePayload_SerializesPackageName() {
            var json = JsonConvert.SerializeObject(new PackageNamePayload("com.example.app"));
            Assert.AreEqual("{\"packageName\":\"com.example.app\"}", json);
        }

        [Test]
        public void CommandTypes_MatchAdminAppEnvelopeTypes() {
            Assert.AreEqual("power/off", CommandTypes.PowerOff);
            Assert.AreEqual("power/reboot", CommandTypes.PowerReboot);
            Assert.AreEqual("app/exitHomeScreen", CommandTypes.ExitHomeScreen);
            Assert.AreEqual("app/kill", CommandTypes.KillApp);
            Assert.AreEqual("app/restart", CommandTypes.RestartApp);
            Assert.AreEqual("app/retryDownload", CommandTypes.RetryAppDownload);
        }
    }
}
