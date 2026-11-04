namespace MXR.SDK.Transport {
    /// <summary>
    /// Close reasons shared with the Admin App
    /// </summary>
    internal static class SocketCloseReasons {
        internal const string Epipe = "epipe";
        internal const string Io = "io";
        internal const string EofMidFrame = "eof-mid-frame";
        internal const string EofBeforeHello = "eof-before-hello";
        internal const string PeerEof = "peer-eof";
        internal const string BadEnvelope = "bad-envelope";
        internal const string OversizeFrame = "oversize-frame";
        internal const string ZeroLengthBody = "zero-length-body";
    }
}
