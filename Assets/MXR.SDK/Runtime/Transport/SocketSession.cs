using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;

using MXR.SDK.Protocol;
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
        private readonly EnvelopeReader _reader;
        private readonly AckTracker _acks;
        private readonly ReplyTracker _replies;
        private readonly SubscriptionRegistry _registry;
        private readonly object _idLock = new object();
        private readonly object _subscriptionLock = new object();
        private readonly Dictionary<long, string> _subscribeIds = new Dictionary<long, string>();
        private readonly HashSet<string> _permanentFailures = new HashSet<string>();

        private long _outboundId = 1;
        private int _protocol = ProtocolVersion.Current;
        private IEnvelopeCodec _postHelloCodec;
        private HandshakeResult _handshake;
        private string _compatibilityError;
        private bool _closed;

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
            _acks = acks;
            _replies = replies;
            _registry = registry;
            _reader = new EnvelopeReader(_connection);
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
            _handshake = FinishHello(clientHello, answer);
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

            lock (_subscriptionLock) {
                if (_permanentFailures.Contains(channel)) {
                    return;
                }
            }

            if (_registry.Subscribe(channel) != SubscribeResult.Subscribed) {
                return;
            }

            var id = NextId();
            lock (_idLock) {
                // A reply can arrive before the write returns.
                lock (_subscriptionLock) {
                    _subscribeIds[id] = channel;
                }

                try {
                    SendSubscribe(id, channel);
                } catch {
                    lock (_subscriptionLock) {
                        _subscribeIds.Remove(id);
                    }

                    throw;
                }
            }
        }

        /// <summary>
        /// Sends one domain command with an empty payload.
        /// The Admin App answers with <c>sys/reply</c> or <c>sys/err</c>.
        /// </summary>
        public void Send(string type) {
            Send(type, null);
        }

        /// <summary>
        /// Sends one domain command. <paramref name="payload"/> is the JSON body, or null when the command has none.
        /// The Admin App answers with <c>sys/reply</c> or <c>sys/err</c>.
        /// </summary>
        public void Send(string type, byte[] payload) {
            Send(type, payload, null);
        }

        /// <summary>
        /// Sends one domain command. <paramref name="onId"/> runs after the id is chosen and before the frame is written,
        /// so a reply can be matched to this request. <paramref name="payload"/> is the JSON body, or null when the command has none.
        /// </summary>
        public void Send(string type, byte[] payload, Action<long> onId) {
            ThrowIfDisposed();
            if (type == null) {
                throw new ArgumentNullException(nameof(type));
            }

            if (type.Length == 0) {
                throw new ArgumentException("Command type is required.", nameof(type));
            }

            if (_handshake == null || _handshake.Compatibility != Compatibility.Compatible) {
                throw new InvalidOperationException("Send requires a compatible handshake.");
            }

            if (_connection.IsClosed) {
                throw new IOException(_connection.CloseReason);
            }

            var id = NextId();
            lock (_idLock) {
                if (onId != null) {
                    onId(id);
                }

                SendTracked(new Envelope {
                    V = _protocol,
                    Type = type,
                    Id = id,
                    Payload = payload
                }, _postHelloCodec);
            }
        }

        /// <summary>
        /// Reads the next inbound ack, snapshot, reply, push, channel failure, incompatible hello, or close.
        /// An inbound <c>sys/ack</c> is <see cref="SessionEventKind.PeerAck"/> and never a snapshot.
        /// </summary>
        public bool TryReadNext(out SessionEvent next) {
            next = null;
            if ((_connection.IsDisposed && !_connection.IsClosed) || _closed) {
                return false;
            }

            if (_compatibilityError != null) {
                next = new SessionEvent(SessionEventKind.Incompatible, null, null, _compatibilityError);
                _compatibilityError = null;
                return true;
            }

            if (_connection.IsClosed) {
                next = ClosedEvent(_connection.CloseReason);
                return true;
            }

            var codec = _postHelloCodec ?? EnvelopeCodecRegistry.HelloCodec;
            if (!_reader.TryReadEnvelope(codec, out var envelope, out var error)) {
                next = ClosedEvent(error);
                return true;
            }

            next = ProcessEnvelope(envelope, codec);
            return true;
        }

        /// <summary>
        /// Handshakes, subscribes to the three state channels, and reads until the socket closes.
        /// </summary>
        /// <returns>How the run finished.</returns>
        public SessionRunResult Run(Action<string> log) {
            return Run(log, null);
        }

        /// <summary>
        /// Handshakes, subscribes to the three state channels, and reads until the socket closes.
        /// <paramref name="onConnected"/> runs after a compatible handshake, before the read loop.
        /// <paramref name="onEvent"/> runs on the reader thread for each inbound event.
        /// </summary>
        /// <returns>How the run finished.</returns>
        internal SessionRunResult Run(Action<string> log, Action onConnected, Action<SessionEvent> onEvent = null) {
            if (log == null) {
                throw new ArgumentNullException(nameof(log));
            }

            try {
                var handshake = Handshake();
                if (handshake.Compatibility != Compatibility.Compatible) {
                    log(TAG + " incompatible " + handshake.Error);
                    return new SessionRunResult.Failed(StringFallback(handshake.Error, "incompatible"));
                }

                onConnected?.Invoke();

                Subscribe(StateChannelNames.RuntimeSettings);
                Subscribe(StateChannelNames.DeviceStatus);
                Subscribe(StateChannelNames.DeviceData);
                Subscribe(StateChannelNames.WifiNetworks);
                Subscribe(StateChannelNames.WifiConnectionStatus);
                Subscribe(StateChannelNames.ContentCommand);

                SessionEvent next;
                while (TryReadNext(out next)) {
                    Log(log, next);
                    onEvent?.Invoke(next);

                    if (next.Kind == SessionEventKind.Closed) {
                        return new SessionRunResult.Closed();
                    }

                    if (next.Kind == SessionEventKind.Incompatible) {
                        return new SessionRunResult.Failed(StringFallback(next.Error, "incompatible"));
                    }
                }

                return new SessionRunResult.Closed();
            } catch (Exception ex) {
                log(TAG + " " + ex.Message);
                return new SessionRunResult.Failed(StringFallback(ex.Message, ex.GetType().Name));
            }
        }

        /// <summary>
        /// Closes the stream. <see cref="LibcSocketStream.Close"/> shuts the fd down.
        /// </summary>
        public void Dispose() {
            _connection.Dispose();
        }

        #region HANDSHAKE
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
                if (!_reader.TryReadEnvelope(EnvelopeCodecRegistry.HelloCodec, out var envelope, out var error)) {
                    throw new IOException(error);
                }

                if (envelope.Type == ProtocolTypes.Ack && envelope.ReplyTo == helloId) {
                    if (!sawAck) {
                        CompleteTrackedResponse(envelope);
                        sawAck = true;
                    }

                    continue;
                }

                if ((envelope.Type != ProtocolTypes.Reply && envelope.Type != ProtocolTypes.Err)
                || envelope.ReplyTo != helloId) {
                    _connection.Close(SocketConnection.Err_Io);
                    throw new IOException("Unexpected envelope during hello: " + envelope.Type);
                }

                answer = answer ?? envelope;
            }

            return answer;
        }

        private HandshakeResult FinishHello(HelloPayload clientHello, Envelope answer) {
            CompleteTrackedResponse(answer);

            if (answer.Type == ProtocolTypes.Err) {
                var code = answer.GetErrorPayload()?.Code;
                var error = string.IsNullOrEmpty(code)
                    ? "Admin App rejected the hello with sys/err."
                    : $"Admin App rejected the hello with sys/err ({code}).";
                return RejectHello(answer, IncompatibilityReason.RejectedByAdminApp, error);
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
                AckIfRequired(answer, _postHelloCodec);
                return result;
            }

            _compatibilityError = result.Error;
            AckIfRequired(answer, EnvelopeCodecRegistry.HelloCodec);
            return result;
        }

        private HandshakeResult RejectHello(Envelope answer, IncompatibilityReason reason, string error) {
            AckIfRequired(answer, EnvelopeCodecRegistry.HelloCodec);
            var rejected = HandshakeResult.CreateIncompatible(reason, error);
            _compatibilityError = rejected.Error;
            return rejected;
        }
        #endregion

        #region SESSION EVENT CREATION
        private SessionEvent ProcessEnvelope(Envelope envelope, IEnvelopeCodec codec) {
            if (envelope.Type == ProtocolTypes.Ack) {
                CompleteTrackedResponse(envelope);
                return new SessionEvent(SessionEventKind.PeerAck, null, null, null);
            }

            AckIfRequired(envelope, codec);

            if (envelope.Type == ProtocolTypes.Push) {
                return new SessionEvent(SessionEventKind.Push, envelope.Channel, envelope.Payload, null);
            }

            if (envelope.Type == ProtocolTypes.Reply || envelope.Type == ProtocolTypes.Err) {
                CompleteTrackedResponse(envelope);
                return ApplyAnswer(envelope);
            }

            _connection.Close(SocketConnection.Err_Io);
            return ClosedEvent(SocketConnection.Err_Io);
        }

        private SessionEvent ApplyAnswer(Envelope envelope) {
            var channel = TakeSubscriptionChannel(envelope.ReplyTo);
            var error = envelope.GetErrorPayload();

            if (envelope.Type == ProtocolTypes.Reply) {
                if (channel != null) {
                    if (_registry.MarkSnapshotReceived(channel) == SnapshotReceivedResult.Received) {
                        return new SessionEvent(SessionEventKind.Snapshot, channel, envelope.Payload, null, envelope.ReplyTo);
                    }
                }

                // An already recorded or missing subscription isn't a new snapshot, but the reply is still valid.
                return new SessionEvent(SessionEventKind.Reply, null, envelope.Payload, null, envelope.ReplyTo);
            }

            if (channel != null) {
                _registry.MarkSubscribeFailed(channel);
                if (error == null || !error.Retryable) {
                    lock (_subscriptionLock) {
                        _permanentFailures.Add(channel);
                    }
                }
            }

            return new SessionEvent(SessionEventKind.ChannelFailed, channel, null, error.GetErrorString(), envelope.ReplyTo);
        }

        private SessionEvent ClosedEvent(string reason) {
            _closed = true;
            return new SessionEvent(SessionEventKind.Closed, null, null, reason);
        }
        #endregion

        #region SUBSCRIPTION
        private string TakeSubscriptionChannel(long? replyTo) {
            if (!replyTo.HasValue) {
                return null;
            }

            var id = replyTo.Value;
            lock (_subscriptionLock) {
                if (!_subscribeIds.TryGetValue(id, out var channel)) {
                    return null;
                }

                _subscribeIds.Remove(id);
                return channel;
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
        #endregion

        private void AckIfRequired(Envelope envelope, IEnvelopeCodec codec) {
            if (!AckFactory.RequiresAck(envelope) || !envelope.Id.HasValue) {
                return;
            }

            var ack = AckFactory.CreateAck(envelope.Id.Value, envelope.V);
            // WriteFrame handles connection failure; the inbound message is still delivered.
            _connection.WriteFrame(codec.Serialize(ack));
        }

        private void CompleteTrackedResponse(Envelope envelope) {
            if (!envelope.ReplyTo.HasValue) {
                return;
            }

            var id = envelope.ReplyTo.Value;
            if (envelope.Type == ProtocolTypes.Ack) {
                _acks.CompleteAckFromReceiver(new ReceiverAck(id));
            } else if (envelope.Type == ProtocolTypes.Reply || envelope.Type == ProtocolTypes.Err) {
                _replies.CompleteReplyFromReceiver(new ReceiverReply(id, envelope));
            }
        }

        private void SendTracked(Envelope envelope, IEnvelopeCodec codec) {
            _acks.RegisterSent(envelope);
            _replies.RegisterRequest(envelope);

            var write = _connection.WriteFrame(codec.Serialize(envelope));
            if (write is FrameWrite.Closed closed) {
                throw new IOException(closed.Reason);
            }

            if (write is FrameWrite.Failed failed) {
                ExceptionDispatchInfo.Capture(failed.Exception).Throw();
            }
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
                log(TAG + $" push {next.Channel} with {GetString(next.Payload).Length} chars");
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

        static string StringFallback(string reason, string fallback) {
            if (string.IsNullOrEmpty(reason)) {
                return fallback;
            }

            return reason;
        }

        static string GetString(byte[] payload) {
            if (payload == null || payload.Length == 0) {
                return "";
            }

            return Encoding.UTF8.GetString(payload);
        }
    }
}
