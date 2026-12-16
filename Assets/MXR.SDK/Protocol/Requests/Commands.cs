namespace MXR.SDK.Protocol {
    /// <summary>
    /// Domain command routing keys. These are envelope <c>type</c> values, not <see cref="ProtocolTypes"/>.
    /// The strings match the Admin App <c>IpcRequest.Command</c> types.
    /// </summary>
    public static class Commands {
        public const string PowerOff = "power/off";
        public const string PowerReboot = "power/reboot";

        public const string ExitHomeScreen = "app/exitHomeScreen";
        public const string KillApp = "app/kill";
        public const string RestartApp = "app/restart";
        public const string RetryAppDownload = "app/retryDownload";
        public const string SetHomeScreenState = "app/setHomeScreenState";

        public const string WifiScan = "wifi/scan";
        public const string WifiEnable = "wifi/enable";
        public const string WifiConnectionStatus = "wifi/connectionStatus";
        public const string WifiConnect = "wifi/connect";
        public const string WifiForget = "wifi/forget";
        public const string WifiDisable = "wifi/disable";

        public const string EnableKiosk = "runtimeSettings/enableKiosk";
        public const string DisableKiosk = "runtimeSettings/disableKiosk";
        public const string OverrideKioskApp = "runtimeSettings/overrideKioskApp";

        public const string UploadDeviceLogs = "diagnostics/uploadLogs";
        public const string CheckDb = "diagnostics/checkDb";

        public const string RequestCastingCode = "casting/requestCode";
        public const string StopCasting = "casting/stop";
    }
}
