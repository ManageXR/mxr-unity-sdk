using Newtonsoft.Json;

namespace MXR.SDK.Protocol {
    /// <summary>
    /// JSON body for <c>app/kill</c>, <c>app/restart</c>, and <c>app/retryDownload</c>.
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
}
