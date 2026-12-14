namespace MXR.SDK.Transport {
    /// <summary>
    /// What <see cref="SocketSession.TryReadNext"/> yielded.
    /// </summary>
    public enum SessionEventKind {
        /// <summary>
        /// An inbound <c>sys/ack</c>. This is not a hello result or a snapshot.
        /// </summary>
        PeerAck,

        /// <summary>
        /// The subscribe reply snapshot for one channel.
        /// </summary>
        Snapshot,

        /// <summary>
        /// A <c>sys/reply</c> that is not a subscribe snapshot.
        /// </summary>
        Reply,

        /// <summary>
        /// A <c>state/push</c> on a subscribed channel.
        /// </summary>
        Push,

        /// <summary>
        /// A subscribe was rejected.
        /// </summary>
        ChannelFailed,

        /// <summary>
        /// Hello did not produce a usable session.
        /// </summary>
        Incompatible,

        /// <summary>
        /// The socket is closed. <see cref="SessionEvent.Error"/> is the close reason.
        /// </summary>
        Closed
    }

    /// <summary>
    /// One inbound outcome from <see cref="SocketSession"/>.
    /// </summary>
    public sealed class SessionEvent {
        /// <summary>
        /// Creates a session event.
        /// </summary>
        public SessionEvent(SessionEventKind kind, string channel, byte[] payload, string error, long? replyTo = null) {
            Kind = kind;
            Channel = channel;
            Payload = payload;
            Error = error;
            ReplyTo = replyTo;
        }

        /// <summary>
        /// Which outcome this is.
        /// </summary>
        public SessionEventKind Kind { get; }

        /// <summary>
        /// Channel for a snapshot, push, or failed subscribe.
        /// </summary>
        public string Channel { get; }

        /// <summary>
        /// Snapshot, reply, or push JSON bytes. Opaque at this layer.
        /// </summary>
        public byte[] Payload { get; }

        /// <summary>
        /// Incompatible reason, channel error, or close reason.
        /// </summary>
        public string Error { get; }

        /// <summary>
        /// The request id this snapshot, reply, or channel failure answers. Null when the frame has no <c>replyTo</c>.
        /// </summary>
        public long? ReplyTo { get; }
    }

    /// <summary>
    /// How <see cref="SocketSession.Run"/> finished. The subtypes are the two endings.
    /// </summary>
    public abstract class SessionRunResult {
        private SessionRunResult() { }

        /// <summary>
        /// The socket closed after a compatible handshake.
        /// </summary>
        public sealed class Closed : SessionRunResult {
            /// <summary>
            /// Creates a close result. A close carries no failure text.
            /// </summary>
            public Closed() { }
        }

        /// <summary>
        /// The hello is incompatible or the read loop threw.
        /// </summary>
        public sealed class Failed : SessionRunResult {
            /// <summary>
            /// Creates a failed run. <paramref name="failure"/> is the reason.
            /// </summary>
            public Failed(string failure) {
                Failure = failure;
            }

            /// <summary>
            /// Why the run failed.
            /// </summary>
            public string Failure { get; }
        }
    }
}
