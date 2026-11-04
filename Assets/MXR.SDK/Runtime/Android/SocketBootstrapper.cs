using System;
using System.Collections.Generic;

using UnityEngine;
using UnityEngine.Scripting;

namespace MXR.SDK {
    /// <summary>
    /// Binds the Admin App service that declares <see cref="SocketBootstrapAction"/> and takes the handed-over socket fd.
    /// Every Admin App flavor, including preload, declares that action. SOCKET_IPC off makes onBind return null.
    /// The bootstrapper then reports that no socket arrived.
    /// </summary>
    public sealed class SocketBootstrapper {
        public const int Bootstrap = 1;
        public const string ExtraSocket = "socket";
        public const string ServiceClass = "com.mightyimmersion.mightylibrary.ipc.SocketBootstrapService";
        public const string SocketBootstrapAction = "com.mightyimmersion.mightylibrary.ipc.action.SOCKET_BOOTSTRAP";
        public const string NotHandedOver = "the socket was not handed over";

        private const string Tag = "SocketBootstrapper";
        private const string AdminAppPackagePrefix = "com.mightyimmersion.mightyplatform.adminapp";

        // Our handler only. The service reply leaves what at 0, so this never collides with it.
        private const int ReplyTimeout = 2;
        private const long ReplyTimeoutMs = 10000;

        private Action<int> _onSocketHandedOver;
        private Action<string> _onSocketNotHandedOver;
        private bool _reported;
        private bool _handedOver;

        private Connection _connection;
        private ReplyCallback _replyCallback;
        private AndroidJavaObject _handler;
        private AndroidJavaObject _messenger;

        private bool IsAndroidRuntime() {
            return Application.platform == RuntimePlatform.Android;
        }

        /// <summary>
        /// Binds the Admin App socket service. <paramref name="onSocketHandedOver"/> receives the detached fd.
        /// <paramref name="onSocketNotHandedOver"/> receives <see cref="NotHandedOver"/> when no socket arrives.
        /// </summary>
        public void Bind(Action<int> onSocketHandedOver, Action<string> onSocketNotHandedOver) {
            _onSocketHandedOver = onSocketHandedOver;
            _onSocketNotHandedOver = onSocketNotHandedOver;

            if (IsAndroidRuntime()) {
                var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                var context = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                if (context == null) {
                    ReportSocketNotHandedOver("current activity was null");
                    return;
                }

                _connection = new Connection(this);
                _replyCallback = new ReplyCallback(this);
                var looper = new AndroidJavaClass("android.os.Looper").CallStatic<AndroidJavaObject>("getMainLooper");
                _handler = new AndroidJavaObject("android.os.Handler", looper, _replyCallback);
                _messenger = new AndroidJavaObject("android.os.Messenger", _handler);

                string failureDetail;
                var service = FindBootstrapService(context, out failureDetail);
                if (service == null) {
                    ReportSocketNotHandedOver(failureDetail);
                    return;
                }

                var intent = new AndroidJavaObject("android.content.Intent");
                var component = new AndroidJavaObject(
                    "android.content.ComponentName",
                    service.Get<string>("packageName"),
                    service.Get<string>("name"));
                intent.Call<AndroidJavaObject>("setComponent", component);
                int flags = new AndroidJavaClass("android.content.Context").GetStatic<int>("BIND_AUTO_CREATE");
                bool requested;
                try {
                    requested = context.Call<bool>("bindService", intent, _connection, flags);
                }
                catch (AndroidJavaException) {
                    ReportSocketNotHandedOver("bind was rejected");
                    return;
                }

                if (!requested) {
                    ReportSocketNotHandedOver("bindService returned false");
                }
            }
            else {
                ReportSocketNotHandedOver("socket bootstrap is Android only");
            }
        }

        private void ReportSocketNotHandedOver(string detail) {
            if (_reported || _handedOver) {
                return;
            }

            _reported = true;
            CancelReplyTimeout();
            Debug.LogWarning(Tag + ": " + NotHandedOver + " (" + detail + ")");
            if (_onSocketNotHandedOver != null) {
                _onSocketNotHandedOver(NotHandedOver);
            }
        }

        private void ReportSocketHandedOver(int fd) {
            // BIND_AUTO_CREATE reconnects after the service dies. A second fd is closed and ignored.
            if (_reported || _handedOver) {
                if (IsAndroidRuntime()) {
                    CloseDetachedFd(fd);
                }

                return;
            }

            _handedOver = true;
            CancelReplyTimeout();
            if (_onSocketHandedOver != null) {
                _onSocketHandedOver(fd);
            }
        }

        private void ArmReplyTimeout() {
            if (IsAndroidRuntime()) {
                _handler.Call<bool>("sendEmptyMessageDelayed", ReplyTimeout, ReplyTimeoutMs);
            }
        }

        private void CancelReplyTimeout() {
            if (_handler != null) {
                if(IsAndroidRuntime()) {
                    _handler.Call("removeMessages", ReplyTimeout);
                }
            }
        }

        private static AndroidJavaObject FindBootstrapService(AndroidJavaObject context, out string failureDetail) {
            failureDetail = "Admin App package was not visible";
            try {
                var manager = context.Call<AndroidJavaObject>("getPackageManager");
                var query = new AndroidJavaObject("android.content.Intent", SocketBootstrapAction);
                var services = manager.Call<AndroidJavaObject>("queryIntentServices", query, 0);
                int count = services.Call<int>("size");

                // Get all installed admin app packages
                var matches = new List<AndroidJavaObject>();
                for (int i = 0; i < count; i++) {
                    var info = services.Call<AndroidJavaObject>("get", i);
                    var service = info.Get<AndroidJavaObject>("serviceInfo");
                    if (service == null) {
                        continue;
                    }

                    if (IsAdminAppPackage(service.Get<string>("packageName"))) {
                        matches.Add(service);
                    }
                }

                // If there's no match, fail.
                // If there's only one match, return that.
                // If there are more than one, we prefer a system app (preloads)
                if (matches.Count == 0) {
                    return null;
                }

                if (matches.Count == 1) {
                    failureDetail = null;
                    return matches[0];
                }

                // Get every match that is a system package. 
                // If there's only one, return that. Otherwise fail because
                // we have multiple packages visible.
                AndroidJavaObject systemMatch = null;
                int systemCount = 0;
                string names = null;
                for (int i = 0; i < matches.Count; i++) {
                    string packageName = matches[i].Get<string>("packageName");
                    names = names == null ? packageName : names + ", " + packageName;
                    if (IsSystemPackage(matches[i])) {
                        systemCount++;
                        systemMatch = matches[i];
                    }
                }

                if (systemCount == 1) {
                    failureDetail = null;
                    return systemMatch;
                }

                failureDetail = "multiple Admin App packages visible (" + names + ")";
                return null;
            }
            catch (AndroidJavaException ex) {
                Debug.LogWarning(Tag + ": package scan failed " + ex.Message);
                return null;
            }
        }

        private static bool IsAdminAppPackage(string packageName) {
            return packageName == AdminAppPackagePrefix
                || (packageName != null && packageName.StartsWith(AdminAppPackagePrefix + "."));
        }

        private static bool IsSystemPackage(AndroidJavaObject service) {
            var appInfo = service.Get<AndroidJavaObject>("applicationInfo");
            if (appInfo == null) {
                return false;
            }

            int flags = appInfo.Get<int>("flags");
            var appInfoClass = new AndroidJavaClass("android.content.pm.ApplicationInfo");
            int systemFlag = appInfoClass.GetStatic<int>("FLAG_SYSTEM");
            int updatedSystemFlag = appInfoClass.GetStatic<int>("FLAG_UPDATED_SYSTEM_APP");
            return (flags & (systemFlag | updatedSystemFlag)) != 0;
        }

        private static void CloseDetachedFd(int fd) {
            var adopted = new AndroidJavaClass("android.os.ParcelFileDescriptor").CallStatic<AndroidJavaObject>("adoptFd", fd);
            adopted.Call("close");
        }

        private sealed class Connection : AndroidJavaProxy {
            readonly SocketBootstrapper _owner;

            public Connection(SocketBootstrapper owner)
                : base("android.content.ServiceConnection") {
                _owner = owner;
            }

            [Preserve]
            public void onServiceConnected(AndroidJavaObject name, AndroidJavaObject service) {
                if (service == null) {
                    _owner.ReportSocketNotHandedOver("onBind returned null");
                    return;
                }

                if (_owner._handedOver) {
                    return;
                }

                var message = new AndroidJavaClass("android.os.Message").CallStatic<AndroidJavaObject>("obtain");
                message.Set("what", Bootstrap);
                message.Set("replyTo", _owner._messenger);
                try {
                    var remote = new AndroidJavaObject("android.os.Messenger", service);
                    remote.Call("send", message);
                    _owner.ArmReplyTimeout();
                }
                catch (AndroidJavaException) {
                    _owner.ReportSocketNotHandedOver("bootstrap send failed");
                }
            }

            [Preserve]
            public void onServiceDisconnected(AndroidJavaObject name) {
            }

            [Preserve]
            public void onBindingDied(AndroidJavaObject name) {
                _owner.ReportSocketNotHandedOver("binding died");
            }

            [Preserve]
            public void onNullBinding(AndroidJavaObject name) {
                _owner.ReportSocketNotHandedOver("onBind returned null");
            }
        }

        private sealed class ReplyCallback : AndroidJavaProxy {
            readonly SocketBootstrapper _owner;

            public ReplyCallback(SocketBootstrapper owner)
                : base("android.os.Handler$Callback") {
                _owner = owner;
            }

            [Preserve]
            public bool handleMessage(AndroidJavaObject message) {
                if (message.Get<int>("what") == ReplyTimeout) {
                    _owner.ReportSocketNotHandedOver("bootstrap reply timed out");
                    return true;
                }

                var data = message.Call<AndroidJavaObject>("getData");
                if (data == null) {
                    _owner.ReportSocketNotHandedOver("reply had no socket");
                    return true;
                }

                var parcelClass = new AndroidJavaClass("java.lang.Class")
                    .CallStatic<AndroidJavaObject>("forName", "android.os.ParcelFileDescriptor");

                data.Call("setClassLoader", parcelClass.Call<AndroidJavaObject>("getClassLoader"));

                var pfd = data.Call<AndroidJavaObject>("getParcelable", ExtraSocket);
                if (pfd == null) {
                    _owner.ReportSocketNotHandedOver("reply had no socket");
                    return true;
                }

                _owner.ReportSocketHandedOver(pfd.Call<int>("detachFd"));
                return true;
            }
        }
    }
}
