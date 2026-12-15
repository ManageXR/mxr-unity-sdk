using MXR.SDK.Protocol;
using MXR.SDK.Protocol.Subscriptions;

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
            Assert.AreEqual("power/off", Commands.PowerOff);
            Assert.AreEqual("power/reboot", Commands.PowerReboot);
            Assert.AreEqual("app/exitHomeScreen", Commands.ExitHomeScreen);
            Assert.AreEqual("app/kill", Commands.KillApp);
            Assert.AreEqual("app/restart", Commands.RestartApp);
            Assert.AreEqual("app/retryDownload", Commands.RetryAppDownload);
            Assert.AreEqual("wifi/scan", Commands.WifiScan);
            Assert.AreEqual("wifi/enable", Commands.WifiEnable);
            Assert.AreEqual("wifi/connectionStatus", Commands.WifiConnectionStatus);
            Assert.AreEqual("wifi/connect", Commands.WifiConnect);
            Assert.AreEqual("wifi/forget", Commands.WifiForget);
            Assert.AreEqual("wifi/disable", Commands.WifiDisable);
            Assert.AreEqual("runtimeSettings/enableKiosk", Commands.EnableKiosk);
            Assert.AreEqual("runtimeSettings/disableKiosk", Commands.DisableKiosk);
            Assert.AreEqual("runtimeSettings/overrideKioskApp", Commands.OverrideKioskApp);
            Assert.AreEqual("diagnostics/uploadLogs", Commands.UploadDeviceLogs);
            Assert.AreEqual("diagnostics/checkDb", Commands.CheckDb);
            Assert.AreEqual("casting/requestCode", Commands.RequestCastingCode);
            Assert.AreEqual("casting/stop", Commands.StopCasting);
            Assert.AreEqual("app/setHomeScreenState", Commands.SetHomeScreenState);
        }

        [Test]
        public void Analytics_Log_MatchesAdminApp() {
            Assert.AreEqual("analytics/log", Analytics.Log);
        }

        [Test]
        public void WifiNetworkPayload_Connect_SerializesSsidAndPassword() {
            var json = JsonConvert.SerializeObject(new WifiNetworkPayload("Cafe", "secret"));
            Assert.AreEqual("{\"ssid\":\"Cafe\",\"password\":\"secret\"}", json);
        }

        [Test]
        public void WifiNetworkPayload_Forget_OmitsNullPassword() {
            var json = JsonConvert.SerializeObject(new WifiNetworkPayload("Cafe", null));
            Assert.AreEqual("{\"ssid\":\"Cafe\"}", json);
        }

        [Test]
        public void WifiNetworkPayload_EmptyPassword_IsWritten() {
            var json = JsonConvert.SerializeObject(new WifiNetworkPayload("Cafe", ""));
            Assert.AreEqual("{\"ssid\":\"Cafe\",\"password\":\"\"}", json);
        }

        [Test]
        public void WifiChannelNames_MatchAdminAppPushChannels() {
            Assert.AreEqual("wifiNetworks", StateChannelNames.WifiNetworks);
            Assert.AreEqual("wifiConnectionStatus", StateChannelNames.WifiConnectionStatus);
            Assert.AreEqual("contentCommand", StateChannelNames.ContentCommand);
        }
    }
}
