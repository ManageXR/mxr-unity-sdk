using Newtonsoft.Json;

namespace MXR.SDK.Protocol {
    /// <summary>
    /// JSON body for <c>app/kill</c>, <c>app/restart</c>, <c>app/retryDownload</c>, and
    /// <c>runtimeSettings/overrideKioskApp</c>.
    /// The field name matches Admin App <c>AppBase.packageName</c>.
    /// </summary>
    public sealed class PackageNamePayload {
        /// <summary>
        /// Android package name.
        /// </summary>
        [JsonProperty("packageName")]
        public string PackageName;

        /// <summary>
        /// Creates a payload for one package name.
        /// </summary>
        public PackageNamePayload(string packageName) {
            PackageName = packageName;
        }
    }

    /// <summary>
    /// JSON body for <c>wifi/connect</c> and <c>wifi/forget</c>.
    /// Field names match Admin App <c>WifiNetwork</c>. A null password is omitted, which is the forget shape.
    /// </summary>
    public sealed class WifiNetworkPayload {
        /// <summary>
        /// Network name.
        /// </summary>
        [JsonProperty("ssid")]
        public string Ssid;

        /// <summary>
        /// Network password. Omitted when null.
        /// </summary>
        [JsonProperty("password", NullValueHandling = NullValueHandling.Ignore)]
        public string Password;

        /// <summary>
        /// Creates a payload for a network. Pass a null password for <c>wifi/forget</c>.
        /// </summary>
        public WifiNetworkPayload(string ssid, string password) {
            Ssid = ssid;
            Password = password;
        }
    }
}
