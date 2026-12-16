namespace MXR.SDK.Protocol.Diagnostics {
    /// <summary>
    /// Whether the socket is up. Independent of data readiness.
    /// </summary>
    internal enum TransportState {
        /// <summary>
        /// No live socket.
        /// </summary>
        DISCONNECTED,

        /// <summary>
        /// Bootstrap or connect is in progress.
        /// </summary>
        CONNECTING,

        /// <summary>
        /// The socket is up.
        /// </summary>
        CONNECTED
    }
}
