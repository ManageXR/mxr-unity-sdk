using MXR.SDK.Protocol;

namespace MXR.SDK.Transport {
    /// <summary>
    /// Reads a frame from the connection and decodes its envelope.
    /// An undecodable envelope closes the connection.
    /// </summary>
    internal sealed class EnvelopeReader {
        private const string Err_BadEnvelope = "bad-envelope";

        private readonly SocketConnection _connection;

        internal EnvelopeReader(SocketConnection connection) {
            _connection = connection;
        }

        internal bool TryReadEnvelope(IEnvelopeCodec codec, out Envelope envelope, out string error) {
            // If connection is already errored out, we'd be unable to read an envelope
            error = _connection.CloseReason;
            if (error != null) {
                envelope = null;
                return false;
            }

            // Failure to read a frame for decoding into an envelope 
            var frame = _connection.ReadFrame(out error);
            if (error != null) {
                envelope = null;
                return false;
            }
            
            // Attempting to decode an envelope from a frame. A bad/malformed envelope
            // would fail here. EnvelopeReader will close the connection.
            var body = ((FrameRead.Decoded)frame).Body;
            if (codec.TryDeserialize(body, out envelope, out error) && envelope != null) {
                return true;
            }

            envelope = null;
            if (string.IsNullOrEmpty(error)) {
                error = Err_BadEnvelope;
            }

            _connection.Close(error);
            return false;
        }
    }
}
