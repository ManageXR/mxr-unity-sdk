namespace MXR.SDK.Protocol.Subscriptions {
    /// <summary>
    /// Known state channel names on the V2 wire.
    /// </summary>
    public static class StateChannelNames {
        /// <summary>
        /// Current device status snapshot channel.
        /// </summary>
        public const string DeviceStatus = "deviceStatus";

        /// <summary>
        /// Runtime settings summary snapshot channel.
        /// </summary>
        public const string RuntimeSettings = "runtimeSettings";

        /// <summary>
        /// Device data snapshot channel.
        /// </summary>
        public const string DeviceData = "deviceData";

        /// <summary>
        /// Wi-Fi scan results. The Admin App publishes <c>wifiNetworks</c> after <c>wifi/scan</c> and <c>wifi/enable</c>.
        /// <c>stateReply</c> answers <c>state/unknownChannel</c> for this name and the transport then drops the subscription,
        /// so the session does not subscribe. A push is still applied if one arrives.
        /// </summary>
        public const string WifiNetworks = "wifiNetworks";

        /// <summary>
        /// Current Wi-Fi connection. The Admin App publishes <c>wifiConnectionStatus</c> after <c>wifi/connectionStatus</c>.
        /// <c>stateReply</c> answers <c>state/unknownChannel</c> for this name and the transport then drops the subscription,
        /// so the session does not subscribe. A push is still applied if one arrives.
        /// </summary>
        public const string WifiConnectionStatus = "wifiConnectionStatus";

        /// <summary>
        /// Inbound content commands. The Admin App accepts this subscription with an empty reply
        /// and pushes <c>{action, data}</c> JSON to the Home Screen socket.
        /// </summary>
        public const string ContentCommand = "contentCommand";
    }
}
