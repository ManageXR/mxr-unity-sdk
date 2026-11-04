using System;

namespace MXR.SDK.Transport {
    /// <summary>
    /// Player destroy, pause, and resume. The player bridge forwards the Unity messages.
    /// Tests pass a fake.
    /// </summary>
    public interface IApplicationLifecycleEvents {
        /// <summary>
        /// The player object was destroyed.
        /// </summary>
        event Action Destroyed;

        /// <summary>
        /// The player was paused.
        /// </summary>
        event Action Paused;

        /// <summary>
        /// The player resumed. The socket client checks the read on this event.
        /// </summary>
        event Action Resumed;
    }
}
