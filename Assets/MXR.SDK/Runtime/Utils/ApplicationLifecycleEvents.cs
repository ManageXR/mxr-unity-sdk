using System;

using UnityEngine;

namespace MXR.SDK.Transport {
    /// <summary>
    /// Forwards <see cref="OnDestroy"/> and <see cref="OnApplicationPause"/> to <see cref="IApplicationLifecycleEvents"/>.
    /// </summary>
    public sealed class ApplicationLifecycleEvents : MonoBehaviour, IApplicationLifecycleEvents {
        /// <summary>
        /// Raised from <see cref="OnDestroy"/>.
        /// </summary>
        public event Action Destroyed;

        /// <summary>
        /// Raised when <see cref="OnApplicationPause"/> is true.
        /// </summary>
        public event Action Paused;

        /// <summary>
        /// Raised when <see cref="OnApplicationPause"/> is false after a pause.
        /// The false Unity sends at startup is ignored.
        /// </summary>
        public event Action Resumed;

        private bool _seenPause;

        [Obsolete("Use static .Create() method instead", true)]
        public ApplicationLifecycleEvents() { }

        /// <summary>
        /// Returns a new play-mode host with component instance per call. 
        /// Returns null outside play mode.
        /// </summary>
        public static ApplicationLifecycleEvents Create() {
            if (!Application.isPlaying)
                return null;

            var host = new GameObject("ApplicationLifecycleEvents");
            DontDestroyOnLoad(host);
            var instance = host.AddComponent<ApplicationLifecycleEvents>();
            return instance;
        }

        private void OnDestroy() {
            Destroyed?.Invoke();
        }

        private void OnApplicationPause(bool pause) {
            if (pause) {
                _seenPause = true;
                Paused?.Invoke();
                return;
            }

            if (!_seenPause)
                return;

            _seenPause = false;
            Resumed?.Invoke();
        }
    }
}
