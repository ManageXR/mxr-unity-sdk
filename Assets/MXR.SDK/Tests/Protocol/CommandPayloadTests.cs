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
            Assert.AreEqual("power/off", CommandTypes.PowerOff);
            Assert.AreEqual("power/reboot", CommandTypes.PowerReboot);
            Assert.AreEqual("app/exitHomeScreen", CommandTypes.ExitHomeScreen);
            Assert.AreEqual("app/kill", CommandTypes.KillApp);
            Assert.AreEqual("app/restart", CommandTypes.RestartApp);
            Assert.AreEqual("app/retryDownload", CommandTypes.RetryAppDownload);
            Assert.AreEqual("wifi/scan", CommandTypes.WifiScan);
            Assert.AreEqual("wifi/enable", CommandTypes.WifiEnable);
            Assert.AreEqual("wifi/connectionStatus", CommandTypes.WifiConnectionStatus);
            Assert.AreEqual("wifi/connect", CommandTypes.WifiConnect);
            Assert.AreEqual("wifi/forget", CommandTypes.WifiForget);
            Assert.AreEqual("wifi/disable", CommandTypes.WifiDisable);
            Assert.AreEqual("runtimeSettings/enableKiosk", CommandTypes.EnableKiosk);
            Assert.AreEqual("runtimeSettings/disableKiosk", CommandTypes.DisableKiosk);
            Assert.AreEqual("runtimeSettings/overrideKioskApp", CommandTypes.OverrideKioskApp);
            Assert.AreEqual("diagnostics/uploadLogs", CommandTypes.UploadDeviceLogs);
            Assert.AreEqual("diagnostics/checkDb", CommandTypes.CheckDb);
            Assert.AreEqual("casting/requestCode", CommandTypes.RequestCastingCode);
            Assert.AreEqual("casting/stop", CommandTypes.StopCasting);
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
