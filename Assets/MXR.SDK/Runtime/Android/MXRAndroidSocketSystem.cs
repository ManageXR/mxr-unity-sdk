using System;
using System.Collections.Generic;
using System.Text;

using MXR.SDK.Protocol;
using MXR.SDK.Protocol.Subscriptions;
using MXR.SDK.Transport;

using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

using UnityEngine;

namespace MXR.SDK {
    /// <summary>
    /// Socket implementation of <see cref="IMXRSystem"/>.
    /// <see cref="MXRManager.Init"/> constructs this on Android when no system is passed.
    /// <see cref="DeviceData"/>, <see cref="DeviceStatus"/>, and <see cref="RuntimeSettingsSummary"/>
    /// come from the socket state channels.
    /// </summary>
    public class MXRAndroidSocketSystem : IMXRSystem {
        private static readonly string Tag = "MXRAndroidSocketSystem";

        private readonly SocketClient _client;
        private bool _connected;
        private string _lastRuntimeSettings = string.Empty;
        private string _lastDeviceStatus = string.Empty;
        private string _lastDeviceData = string.Empty;
        private string _lastWifiNetworks = string.Empty;
        private string _lastWifiConnectionStatus = string.Empty;
        private readonly HashSet<long> _castingReplyIds = new HashSet<long>();
        private readonly object _castingReplyLock = new object();

        /// <summary>
        /// Binds the Admin App socket and applies state-channel snapshots on the player thread.
        /// </summary>
        public MXRAndroidSocketSystem() {
            _client = new SocketClient();
            _client.StateChanged += OnClientState;
            _client.SessionEventReceived += OnSessionEvent;
            OnAvailabilityChange?.Invoke(false);
            _client.Connect();
        }

        public bool LoggingEnabled { get; set; } = true;

        public bool IsAdminAppInstalled =>
            MXRAndroidUtils.NativeUtils.SafeCall<bool>("isAdminAppInstalled");

        public bool IsConnectedToAdminApp => _client.CurrentState == SocketClient.State.Connected;

        public bool IsAvailable => IsConnectedToAdminApp;

        public DeviceData DeviceData { get; private set; }

        public DeviceStatus DeviceStatus { get; private set; }

        public RuntimeSettingsSummary RuntimeSettingsSummary { get; private set; }

        public WifiConnectionStatus WifiConnectionStatus { get; private set; }

        public List<ScannedWifiNetwork> WifiNetworks { get; private set; }

        public ScannedWifiNetwork CurrentNetwork {
            get {
                var status = WifiConnectionStatus;
                var networks = WifiNetworks;
                if (status == null || networks == null || string.IsNullOrEmpty(status.ssid)) {
                    return null;
                }

                for (var i = 0; i < networks.Count; i++) {
                    var network = networks[i];
                    if (network != null && string.Equals(status.ssid, network.ssid)) {
                        return network;
                    }
                }

                return null;
            }
        }

        public CastingCodeStatus CastingCodeStatus { get; private set; }

        public event Action<bool> OnAvailabilityChange;
        public event Action<DeviceData> OnDeviceDataChange;
        public event Action<DeviceStatus> OnDeviceStatusChange;
        public event Action<RuntimeSettingsSummary> OnRuntimeSettingsSummaryChange;
        public event Action<WifiConnectionStatus> OnWifiConnectionStatusChange;
        public event Action<List<ScannedWifiNetwork>> OnWifiNetworksChange;
        public event Action<LaunchMXRHomeScreenCommandData> OnLaunchMXRHomeScreenCommand;
        public event Action<PlayVideoCommandData> OnPlayVideoCommand;
        public event Action<PauseVideoCommandData> OnPauseVideoCommand;
        public event Action<StopVideoCommandData> OnStopVideoCommand;
        public event Action<ResumeVideoCommandData> OnResumeVideoCommand;
        public event Action<CastingCodeStatus> OnCastingCodeStatusChanged;
        public event Action OnHomeScreenStateRequest;
        public event Action OnTerminationNotification;
        public event Action<UserIdentityRequest> OnUserIdentityRequest;

        public void SendUserIdentity(UserIdentityResponse response) { LogIgnored(nameof(SendUserIdentity)); }

        /// <summary>
        /// Raises <see cref="OnDeviceDataChange"/> with the snapshot already received.
        /// </summary>
        public void RefreshDeviceData() {
            var data = DeviceData;
            if (data != null) {
                OnDeviceDataChange?.Invoke(data);
            }
        }

        /// <summary>
        /// Raises <see cref="OnDeviceStatusChange"/> with the snapshot already received.
        /// </summary>
        public void RefreshDeviceStatus() {
            var status = DeviceStatus;
            if (status != null) {
                OnDeviceStatusChange?.Invoke(status);
            }
        }

        /// <summary>
        /// Raises <see cref="OnRuntimeSettingsSummaryChange"/> with the snapshot already received.
        /// </summary>
        public void RefreshRuntimeSettings() {
            var summary = RuntimeSettingsSummary;
            if (summary != null) {
                OnRuntimeSettingsSummaryChange?.Invoke(summary);
            }
        }

        /// <summary>
        /// Asks the Admin App to disable kiosk mode. That envelope is <c>runtimeSettings/disableKiosk</c>,
        /// which the Admin App handles as <c>FORCE_DEFAULT_DEVICE_EXPERIENCE</c>.
        /// </summary>
        public void DisableKioskMode() {
            Send(Commands.DisableKiosk);
        }

        /// <summary>
        /// Asks the Admin App to enable kiosk mode. That envelope is <c>runtimeSettings/enableKiosk</c>,
        /// which the Admin App handles as <c>STOP_FORCING_DEFAULT_DEVICE_EXPERIENCE</c>.
        /// </summary>
        public void EnableKioskMode() {
            Send(Commands.EnableKiosk);
        }

        /// <summary>
        /// Asks the Admin App to set the kiosk app.
        /// </summary>
        public void OverrideKioskApp(string packageName) {
            Send(Commands.OverrideKioskApp, JsonBytes(new PackageNamePayload(packageName)));
        }
        /// <summary>
        /// Asks the Admin App to kill the app.
        /// </summary>
        public void KillApp(string packageName) {
            Send(Commands.KillApp, JsonBytes(new PackageNamePayload(packageName)));
        }

        /// <summary>
        /// Asks the Admin App to retry the download for one package.
        /// </summary>
        public void RetryAppDownload(string packageName) {
            Send(Commands.RetryAppDownload, JsonBytes(new PackageNamePayload(packageName)));
        }

        /// <summary>
        /// Asks the Admin App to retry each download. Each name is one <c>app/retryDownload</c>.
        /// </summary>
        public void RetryAppDownloads(IEnumerable<string> packageNames) {
            if (packageNames == null) {
                throw new ArgumentNullException(nameof(packageNames));
            }

            foreach (var packageName in packageNames) {
                RetryAppDownload(packageName);
            }
        }

        /// <summary>
        /// Asks the Admin App to restart the app.
        /// </summary>
        public void RestartApp(string packageName) {
            Send(Commands.RestartApp, JsonBytes(new PackageNamePayload(packageName)));
        }

        /// <summary>
        /// Asks the Admin App to leave the home screen.
        /// </summary>
        public void ExitLauncher() {
            Send(Commands.ExitHomeScreen);
        }

        /// <summary>
        /// Asks the Admin App to power off.
        /// </summary>
        public void Shutdown() {
            Send(Commands.PowerOff);
        }

        /// <summary>
        /// Asks the Admin App to reboot.
        /// </summary>
        public void Reboot() {
            Send(Commands.PowerReboot);
        }

        /// <summary>
        /// Asks the Admin App for the current Wi-Fi connection.
        /// </summary>
        public void RefreshWifiConnectionStatus() {
            Send(Commands.WifiConnectionStatus);
        }

        /// <summary>
        /// Asks the Admin App to scan for Wi-Fi networks.
        /// </summary>
        public void RefreshWifiNetworks() {
            Send(Commands.WifiScan);
        }

        /// <summary>
        /// Asks the Admin App to connect to a network. A null password is sent as an empty string.
        /// </summary>
        public void ConnectToWifiNetwork(string ssid, string password) {
            if (password == null) {
                password = string.Empty;
            }

            Send(Commands.WifiConnect, JsonBytes(new WifiNetworkPayload(ssid, password)));
        }

        /// <summary>
        /// Asks the Admin App to connect to an enterprise network.
        /// </summary>
        public void ConnectToEnterpriseWifiNetwork(EnterpriseWifiConnectionRequest request) {
            if (request == null) {
                throw new ArgumentNullException(nameof(request));
            }

            var json = JsonConvert.SerializeObject(request, Formatting.None, new StringEnumConverter());
            Send(Commands.WifiConnect, Encoding.UTF8.GetBytes(json));
        }

        /// <summary>
        /// Asks the Admin App to turn Wi-Fi off.
        /// </summary>
        public void DisableWifi() {
            Send(Commands.WifiDisable);
        }

        /// <summary>
        /// Asks the Admin App to turn Wi-Fi on.
        /// </summary>
        public void EnableWifi() {
            Send(Commands.WifiEnable);
        }

        /// <summary>
        /// Asks the Admin App to forget a network. The body is the SSID only.
        /// </summary>
        public void ForgetWifiNetwork(string ssid) {
            Send(Commands.WifiForget, JsonBytes(new WifiNetworkPayload(ssid, null)));
        }
        
        /// <summary>
        /// Asks the Admin App to check the database.
        /// </summary>
        public void Sync() {
            Send(Commands.CheckDb);
        }

        /// <summary>
        /// Asks the Admin App to upload device logs.
        /// </summary>
        public void UploadDeviceLogs() {
            Send(Commands.UploadDeviceLogs);
        }
        
        /// <summary>
        /// Sends home screen state to Admin App
        /// </summary>
        public void SendHomeScreenState(HomeScreenState state) {
            if (state == null) {
                throw new ArgumentNullException(nameof(state));
            }

            Send(Commands.SetHomeScreenState, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(state)));
        }
        
        /// <summary>
        /// Sends an analytics event. <paramref name="eventJson"/> is the body of <c>analytics/log</c>.
        /// </summary>
        public void SendAnalyticsEvent(string eventJson) {
            Send(Analytics.Log, Encoding.UTF8.GetBytes(eventJson));
        }
        
        /// <summary>
        /// Asks the Admin App for a casting code. The <c>sys/reply</c> body is <see cref="CastingCodeStatus"/>.
        /// </summary>
        public void RequestCastingCode() {
            if (!IsConnectedToAdminApp) {
                Log(LogType.Warning, Commands.RequestCastingCode + " ignored. System is not available (not connected to the Admin App).");
                return;
            }

            long tracked = 0;
            try {
                if (!_client.TrySend(Commands.RequestCastingCode, null, id => {
                    tracked = id;
                    TrackCastingReply(id);
                })) {
                    Log(LogType.Warning, Commands.RequestCastingCode + " ignored. System is not available (not connected to the Admin App).");
                }
            } catch (Exception ex) {
                if (tracked != 0) {
                    ForgetCastingReply(tracked);
                }

                Log(LogType.Error, Commands.RequestCastingCode + " failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Asks the Admin App to stop casting.
        /// </summary>
        public void StopCasting() {
            Send(Commands.StopCasting);
        }

        private void OnClientState(SocketClient.State state) {
            Dispatcher.RunOnMainThread(() => {
                if (state == SocketClient.State.Failed) {
                    Log(LogType.Warning, "Socket failed: " + _client.Failure);
                }

                var connected = state == SocketClient.State.Connected;
                if (_connected && !connected) {
                    ClearCastingReplies();
                }

                if (_connected == connected) {
                    return;
                }

                _connected = connected;
                OnAvailabilityChange?.Invoke(connected);
            });
        }

        private void OnSessionEvent(SessionEvent next) {
            if (next.Kind == SessionEventKind.Closed) {
                ClearCastingReplies();
                return;
            }

            // Casting code reply check
            if (next.ReplyTo.HasValue && TakeCastingReply(next.ReplyTo.Value)) {
                if (next.Kind == SessionEventKind.Reply 
                && next.Payload != null 
                && next.Payload.Length > 0) {
                    var codeJson = Encoding.UTF8.GetString(next.Payload);
                    Dispatcher.RunOnMainThread(() => ApplyCastingCode(codeJson));
                }

                return;
            }

            if (next.Kind != SessionEventKind.Snapshot && next.Kind != SessionEventKind.Push) {
                return;
            }

            if (next.Payload == null || next.Payload.Length == 0) {
                return;
            }

            var channel = next.Channel;
            var json = Encoding.UTF8.GetString(next.Payload);
            if (channel == StateChannelNames.ContentCommand) {
                Dispatcher.RunOnMainThread(() => ApplyContentCommand(json));
                return;
            }

            Dispatcher.RunOnMainThread(() => ApplySnapshot(channel, json));
        }

        private void ApplySnapshot(string channel, string json) {
            if (channel == StateChannelNames.RuntimeSettings) {
                ApplyRuntimeSettings(json);
                return;
            }

            if (channel == StateChannelNames.DeviceStatus) {
                ApplyDeviceStatus(json);
                return;
            }

            if (channel == StateChannelNames.DeviceData) {
                ApplyDeviceData(json);
                return;
            }

            if (channel == StateChannelNames.WifiNetworks) {
                ApplyWifiNetworks(json);
                return;
            }

            if (channel == StateChannelNames.WifiConnectionStatus) {
                ApplyWifiConnectionStatus(json);
            }
        }

        private void ApplyContentCommand(string json) {
            try {
                var command = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
                if (command == null) {
                    Log(LogType.Error, "Could not deserialize content command: " + json);
                    return;
                }

                var action = command["action"].ToString();
                var data = command["data"].ToString();
                switch (action) {
                    case Command.LAUNCH_ACTION:
                        RaiseCommand(JsonUtility.FromJson<LaunchMXRHomeScreenCommandData>(data), OnLaunchMXRHomeScreenCommand);
                        break;
                    case Command.PLAY_VIDEO_ACTION:
                        RaiseCommand(JsonUtility.FromJson<PlayVideoCommandData>(data), OnPlayVideoCommand);
                        break;
                    case Command.PAUSE_VIDEO_ACTION:
                        RaiseCommand(JsonUtility.FromJson<PauseVideoCommandData>(data), OnPauseVideoCommand);
                        break;
                    case Command.STOP_VIDEO_ACTION:
                        RaiseCommand(JsonUtility.FromJson<StopVideoCommandData>(data), OnStopVideoCommand);
                        break;
                    case Command.RESUME_VIDEO_ACTION:
                        RaiseCommand(JsonUtility.FromJson<ResumeVideoCommandData>(data), OnResumeVideoCommand);
                        break;
                }
            } catch (Exception ex) {
                Log(LogType.Error, "Could not process content command: " + ex.Message);
            }
        }

        private void RaiseCommand<T>(T data, Action<T> handler) where T : class {
            if (data == null) {
                Log(LogType.Error, "Could not deserialize command data string.");
                return;
            }

            handler?.Invoke(data);
        }

        private void ApplyRuntimeSettings(string json) {
            if (json.Equals(_lastRuntimeSettings)) {
                return;
            }

            var summary = Deserialize<RuntimeSettingsSummary>(json, nameof(RuntimeSettingsSummary));
            if (summary == null) {
                return;
            }

            _lastRuntimeSettings = json;
            RuntimeSettingsSummary = summary;
            OnRuntimeSettingsSummaryChange?.Invoke(summary);
        }

        private void ApplyDeviceStatus(string json) {
            if (json.Equals(_lastDeviceStatus)) {
                return;
            }

            var status = Deserialize<DeviceStatus>(json, nameof(DeviceStatus));
            if (status == null) {
                return;
            }

            _lastDeviceStatus = json;
            DeviceStatus = status;
            OnDeviceStatusChange?.Invoke(status);
        }

        private void ApplyDeviceData(string json) {
            if (json.Equals(_lastDeviceData)) {
                return;
            }

            var data = Deserialize<DeviceData>(json, nameof(DeviceData));
            if (data == null) {
                return;
            }

            _lastDeviceData = json;
            DeviceData = data;
            OnDeviceDataChange?.Invoke(data);
        }

        private void ApplyWifiNetworks(string json) {
            if (json.Equals(_lastWifiNetworks)) {
                return;
            }

            var networks = Deserialize<List<ScannedWifiNetwork>>(json, nameof(WifiNetworks));
            if (networks == null) {
                return;
            }

            _lastWifiNetworks = json;
            WifiNetworks = networks;
            OnWifiNetworksChange?.Invoke(networks);
        }

        private void ApplyWifiConnectionStatus(string json) {
            if (json.Equals(_lastWifiConnectionStatus)) {
                return;
            }

            var status = Deserialize<WifiConnectionStatus>(json, nameof(WifiConnectionStatus));
            if (status == null) {
                return;
            }

            _lastWifiConnectionStatus = json;
            WifiConnectionStatus = status;
            OnWifiConnectionStatusChange?.Invoke(status);
        }

        private void ApplyCastingCode(string json) {
            var status = Deserialize<CastingCodeStatus>(json, nameof(CastingCodeStatus));
            if (status == null) {
                return;
            }

            CastingCodeStatus = status;
            OnCastingCodeStatusChanged?.Invoke(status);
        }

        private void TrackCastingReply(long id) {
            lock (_castingReplyLock) {
                _castingReplyIds.Add(id);
            }
        }

        private void ForgetCastingReply(long id) {
            lock (_castingReplyLock) {
                _castingReplyIds.Remove(id);
            }
        }

        private bool TakeCastingReply(long id) {
            lock (_castingReplyLock) {
                return _castingReplyIds.Remove(id);
            }
        }

        private void ClearCastingReplies() {
            lock (_castingReplyLock) {
                _castingReplyIds.Clear();
            }
        }

        private T Deserialize<T>(string json, string label) where T : class {
            try {
                var settings = new JsonSerializerSettings {
                    Error = (sender, args) => {
                        Log(LogType.Warning, label + " field '" + args.ErrorContext.Path + "': " + args.ErrorContext.Error.Message);
                        args.ErrorContext.Handled = true;
                    }
                };
                var value = JsonConvert.DeserializeObject<T>(json, settings);
                if (value == null) {
                    Log(LogType.Warning, "Failed to deserialize " + label + ": result was null");
                }

                return value;
            } catch (JsonException ex) {
                Log(LogType.Error, "JSON deserialization error in " + label + ": " + ex.Message);
                return null;
            } catch (Exception ex) {
                Log(LogType.Error, "Unexpected error in " + label + ": " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        private void Send(string type) {
            Send(type, null);
        }

        private void Send(string type, byte[] payload) {
            if (!IsConnectedToAdminApp) {
                Log(LogType.Warning, type + " ignored. System is not available (not connected to the Admin App).");
                return;
            }

            try {
                if (!_client.TrySend(type, payload)) {
                    Log(LogType.Warning, type + " ignored. System is not available (not connected to the Admin App).");
                }
            } catch (Exception ex) {
                Log(LogType.Error, type + " failed: " + ex.Message);
            }
        }

        private static byte[] JsonBytes(object value) {
            return Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value));
        }

        private void LogIgnored(string method) {
            Log(LogType.Warning, method + " is not available on the socket system.");
        }

        private void Log(LogType logType, string message) {
            if (LoggingEnabled) {
                Debug.unityLogger.Log(logType, Tag, message);
            }
        }
    }
}
