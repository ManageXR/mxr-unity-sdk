namespace MXR.SDK.Protocol {
    /// <summary>
    /// Analytics routing keys. This is an envelope <c>type</c>.
    /// </summary>
    public static class Analytics {
        /// <summary>
        /// One analytics event. The body is the event JSON.
        /// </summary>
        public const string Log = "analytics/log";
    }
}
