namespace MXR.SDK.Protocol {
    /// <summary>
    /// Domain command routing keys. These are envelope <c>type</c> values, not <see cref="ProtocolTypes"/>.
    /// The strings match the Admin App <c>IpcRequest.Command</c> types.
    /// </summary>
    public static class CommandTypes {
        public const string PowerOff = "power/off";
        public const string PowerReboot = "power/reboot";
    }
}
