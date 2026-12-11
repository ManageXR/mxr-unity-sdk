using System;
using System.IO;
using System.Text;

using MXR.SDK.Protocol;
using MXR.SDK.Protocol.Framing;
using MXR.SDK.Protocol.Guarantee;
using MXR.SDK.Protocol.Handshake;
using MXR.SDK.Protocol.Subscriptions;

namespace MXR.SDK.Transport {
    /// <summary>
    /// One socket session with the Admin App.
    /// <see cref="Handshake"/> agrees the codec. <see cref="Subscribe"/> joins a state channel.
    /// <see cref="TryReadNext"/> yields each inbound ack, snapshot, reply, push, channel failure, incompatible hello, or close.
    /// </summary>
    public sealed class SocketSession : IDisposable {
        const string TAG = "SocketSession";

        private readonly SocketConnection _connection;
        private readonly SessionReader _reader;
        private readonly AckTracker _acks;
        private readonly ReplyTracker _replies;
        private readonly object _idLock = new object();

        private long _outboundId = 1;
        private int _protocol = ProtocolVersion.Current;
        private IEnvelopeCodec _postHelloCodec;
        private HandshakeResult _handshake;

        /// <summary>
        /// Creates a session over an already connected stream.
        /// Production passes a <see cref="LibcSocketStream"/>. Tests pass any stream.
        /// </summary>
        public SocketSession(Stream stream, AckTracker acks, ReplyTracker replies, SubscriptionRegistry registry) {
            if (stream == null) {
                throw new ArgumentNullException(nameof(stream));
            }

            if (acks == null) {
                throw new ArgumentNullException(nameof(acks));
            }

            if (replies == null) {
                throw new ArgumentNullException(nameof(replies));
            }

            if (registry == null) {
                throw new ArgumentNullException(nameof(registry));
            }

            _connection = new SocketConnection(stream);
            _reader = new SessionReader(_connection, acks, replies, registry);
            _acks = acks;
            _replies = replies;
        }

        /// <summary>
        /// Writes <c>sys/hello</c> and waits until both the <c>sys/ack</c> and the correlated reply or error have arrived, in either order.
        /// The ack is not the hello result. An incompatible result is stored for the next <see cref="TryReadNext"/> and leaves the socket open.
        /// </summary>
        public HandshakeResult Handshake() {
            ThrowIfDisposed();
            if (_handshake != null) {
                throw new InvalidOperationException("Handshake already finished.");
            }

            var clientHello = HandshakeNegotiator.CreateClientHello(HandshakeNegotiator.DefaultClientImpl);
            var helloId = SendHello(clientHello);
            var answer = ReadHelloAnswer(helloId);
            _handshake = FinishHello(clientHello, helloId, answer);
            return _handshake;
        }

        /// <summary>
        /// Joins one state channel. A channel already refused with <c>retryable: false</c> is not sent again.
        /// </summary>
        public void Subscribe(string channel) {
            ThrowIfDisposed();
            if (channel == null) {
                throw new ArgumentNullException(nameof(channel));
            }

            if (channel.Length == 0) {
                throw new ArgumentException("Channel is required.", nameof(channel));
            }

            if (_handshake == null || _handshake.Compatibility != Compatibility.Compatible) {
                throw new InvalidOperationException("Subscribe requires a compatible handshake.");
            }

            if (_connection.IsClosed) {
                throw new IOException(_connection.CloseReason);
            }

            if (!_reader.TryBeginSubscribe(channel)) {
                return;
            }

            var id = NextId();
            lock (_idLock) {
                _reader.RegisterSubscribeId(id, channel);
                try {
                    SendSubscribe(id, channel);
                } catch {
                    _reader.UnregisterSubscribeId(id);
                    throw;
                }
            }
        }

        /// <summary>
        /// Reads the next inbound ack, snapshot, reply, push, channel failure, incompatible hello, or close.
        /// An inbound <c>sys/ack</c> is <see cref="SessionEventKind.PeerAck"/> and never a snapshot.
        /// </summary>
        public bool TryReadNext(out SessionEvent next) {
            return _reader.TryReadNext(out next);
        }

        /// <summary>
        /// Handshakes, subscribes to the three state channels, and reads until the socket closes.
        /// </summary>
        public void Run(Action<string> log) {
            if (log == null) {
                throw new ArgumentNullException(nameof(log));
            }

            try {
                var handshake = Handshake();
                if (handshake.Compatibility != Compatibility.Compatible) {
                    log(TAG + " incompatible " + handshake.Error);
                    return;
                }

                Subscribe(StateChannelNames.RuntimeSettings);
                Subscribe(StateChannelNames.DeviceStatus);
                Subscribe(StateChannelNames.DeviceData);

                SessionEvent next;
                while (TryReadNext(out next)) {
                    Log(log, next);
                    if (next.Kind == SessionEventKind.Closed || next.Kind == SessionEventKind.Incompatible) {
                        return;
                    }
                }
            } catch (Exception ex) {
                log(TAG + " " + ex.Message);
            }
        }

        /// <summary>
        /// Closes the stream. <see cref="LibcSocketStream.Close"/> shuts the fd down.
        /// </summary>
        public void Dispose() {
            _connection.Dispose();
        }

        private long SendHello(HelloPayload clientHello) {
            var id = NextId();
            var hello = HandshakeNegotiator.CreateClientHelloEnvelope(clientHello, id, _protocol);
            SendTracked(hello, EnvelopeCodecRegistry.HelloCodec);
            return id;
        }

        private Envelope ReadHelloAnswer(long helloId) {
            Envelope answer = null;
            var sawAck = false;
            while (answer == null || !sawAck) {
                var envelope = RequireHelloEnvelope();
                if (envelope.Type == ProtocolTypes.Ack && envelope.ReplyTo == helloId) {
                    if (!sawAck) {
                        _acks.CompleteAckFromReceiver(new ReceiverAck(helloId));
                        sawAck = true;
                    }

                    continue;
                }

                if (IsHelloAnswer(envelope, helloId) && answer == null) {
                    answer = envelope;
                } else if (!IsHelloAnswer(envelope, helloId)) {
                    _connection.Close(SocketCloseReasons.Io);
                    throw new IOException("Unexpected envelope during hello: " + envelope.Type);
                }
            }

            return answer;
        }

        private Envelope RequireHelloEnvelope() {
            var read = _connection.ReadFrame(out string reason);

            if (reason != null) {
                throw new IOException(reason);
            }

            var helloBytes = ((FrameRead.Decoded)read).Body;
            var helloCodec = EnvelopeCodecRegistry.HelloCodec;
            var envelope = Decode(helloBytes, helloCodec, out string decodeError);
            if (envelope == null) {
                _connection.Close(decodeError);
                throw new IOException(decodeError);
            }

            return envelope;
        }

        private static bool IsHelloAnswer(Envelope envelope, long helloId) {
            return (envelope.Type == ProtocolTypes.Reply || envelope.Type == ProtocolTypes.Err)
                && envelope.ReplyTo == helloId;
        }

        private HandshakeResult FinishHello(HelloPayload clientHello, long helloId, Envelope answer) {
            _replies.CompleteReplyFromReceiver(new ReceiverReply(helloId, answer));

            if (answer.Type == ProtocolTypes.Err) {
                return RejectHello(
                    answer,
                    IncompatibilityReason.RejectedByAdminApp,
                    HandshakeNegotiator.FormatHelloSysErr(answer.Payload));
            }

            string helloError;
            HelloPayload serverHello;
            if (!HandshakeNegotiator.TryReadServerHello(answer, out serverHello, out helloError)) {
                return RejectHello(answer, IncompatibilityReason.BadAdminAppHello, helloError);
            }

            var result = HandshakeNegotiator.Negotiate(clientHello, serverHello);
            if (result.Compatibility == Compatibility.Compatible) {
                _postHelloCodec = result.PostHelloCodec;
                _protocol = result.EffectiveProtocol;
                _connection.SetHelloFinished();
                _reader.SetCodec(result.PostHelloCodec);
                AckIfRequired(answer, _postHelloCodec);
                return result;
            }

            _reader.SetIncompatible(result.Error);
            AckIfRequired(answer, EnvelopeCodecRegistry.HelloCodec);
            return result;
        }

        private HandshakeResult RejectHello(Envelope answer, IncompatibilityReason reason, string error) {
            AckIfRequired(answer, EnvelopeCodecRegistry.HelloCodec);
            var rejected = HandshakeResult.CreateIncompatible(reason, error);
            _reader.SetIncompatible(rejected.Error);
            return rejected;
        }

        // Acks the handshake answer sent by the admin app
        private void AckIfRequired(Envelope envelope, IEnvelopeCodec codec) {
            if (!AckFactory.RequiresAck(envelope) || !envelope.Id.HasValue) {
                return;
            }

            // An ack has no id of its own. The peer does not ack it, so it is not tracked.
            // The peer may already have closed. A failed write closes this session.
            // Handshake still returns its result.
            try {
                WriteEnvelope(AckFactory.CreateAck(envelope.Id.Value, envelope.V), codec);
            } catch (IOException) {
            }
        }

        private void SendSubscribe(long id, string channel) {
            var envelope = new Envelope {
                V = _protocol,
                Type = ProtocolTypes.Subscribe,
                Id = id,
                Channel = channel
            };
            SendTracked(envelope, _postHelloCodec);
        }

        private void SendTracked(Envelope envelope, IEnvelopeCodec codec) {
            _acks.RegisterSent(envelope);
            _replies.RegisterRequest(envelope);
            WriteEnvelope(envelope, codec);
        }

        private void WriteEnvelope(Envelope envelope, IEnvelopeCodec codec) {
            _connection.Write(FrameCodec.Encode(codec.Serialize(envelope)));
        }

        private Envelope Decode(byte[] body, IEnvelopeCodec codec, out string error) {
            Envelope envelope;
            if (!codec.TryDeserialize(body, out envelope, out error)) {
                if (string.IsNullOrEmpty(error)) {
                    error = SocketCloseReasons.BadEnvelope;
                }

                return null;
            }

            return envelope;
        }

        private long NextId() {
            lock (_idLock) {
                var id = _outboundId;
                _outboundId++;
                return id;
            }
        }

        private void ThrowIfDisposed() {
            if (_connection.IsDisposed) {
                throw new ObjectDisposedException(nameof(SocketSession));
            }
        }

        static void Log(Action<string> log, SessionEvent next) {
            if (next.Kind == SessionEventKind.Snapshot) {
                log(TAG + " snapshot " + next.Channel + " " + GetString(next.Payload));
                return;
            }

            if (next.Kind == SessionEventKind.Reply) {
                log(TAG + " reply " + GetString(next.Payload));
                return;
            }

            if (next.Kind == SessionEventKind.Push) {
                log(TAG + " push " + next.Channel + " " + GetString(next.Payload));
                return;
            }

            if (next.Kind == SessionEventKind.Closed) {
                log(TAG + " closed " + next.Error);
                return;
            }

            if (next.Kind == SessionEventKind.ChannelFailed || next.Kind == SessionEventKind.Incompatible) {
                log(TAG + " " + next.Kind + " " + next.Channel + " " + next.Error);
            }
        }

        static string GetString(byte[] payload) {
            if (payload == null || payload.Length == 0) {
                return "";
            }

            return Encoding.UTF8.GetString(payload);
        }
    }
}
