using System.Collections.Generic;
using System.IO;
using System.Text;

using MXR.SDK.Protocol;
using MXR.SDK.Protocol.Framing;
using MXR.SDK.Protocol.Guarantee;
using MXR.SDK.Protocol.Subscriptions;

using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace MXR.SDK.Transport {
    /// <summary>
    /// Inbound frames for one socket session.
    /// Reads events from the connection and keeps the subscribe map.
    /// The session runs handshake and subscribe, then calls down.
    /// </summary>
    internal sealed class SessionReader {
        private static readonly JsonSerializerSettings ErrorSettings = new JsonSerializerSettings {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        };

        private readonly SocketConnection _connection;
        private readonly AckTracker _acks;
        private readonly ReplyTracker _replies;
        private readonly SubscriptionRegistry _registry;
        private readonly object _mapLock = new object();
        private readonly Dictionary<long, string> _subscribeIds = new Dictionary<long, string>();
        private readonly HashSet<string> _permanentFailures = new HashSet<string>();

        private IEnvelopeCodec _codec;
        private string _compatibilityError;
        private bool _closeDelivered;

        internal SessionReader(
            SocketConnection connection,
            AckTracker acks,
            ReplyTracker replies,
            SubscriptionRegistry registry
        ) {
            _connection = connection;
            _acks = acks;
            _replies = replies;
            _registry = registry;
        }

        internal void SetCodec(IEnvelopeCodec codec) {
            _codec = codec;
        }

        internal void SetIncompatible(string error) {
            _compatibilityError = error;
        }

        internal bool TryBeginSubscribe(string channel) {
            lock (_mapLock) {
                if (_permanentFailures.Contains(channel))
                    return false;
            }

            return _registry.Subscribe(channel) == SubscribeResult.Subscribed;
        }

        internal void RegisterSubscribeId(long id, string channel) {
            lock (_mapLock) {
                _subscribeIds[id] = channel;
            }
        }

        internal void UnregisterSubscribeId(long id) {
            lock (_mapLock) {
                _subscribeIds.Remove(id);
            }
        }

        internal bool TryReadNext(out SessionEvent next) {
            next = null;
            if (_connection.IsDisposed && !_connection.IsClosed) {
                return false;
            }

            if (_closeDelivered) {
                return false;
            }

            if (_compatibilityError != null) {
                next = new SessionEvent(SessionEventKind.Incompatible, null, null, _compatibilityError);
                _compatibilityError = null;
                return true;
            }

            if (_connection.IsClosed) {
                _closeDelivered = true;
                next = new SessionEvent(SessionEventKind.Closed, null, null, _connection.CloseReason);
                return true;
            }

            var read = _connection.ReadFrame(out string closingReason);

            if (closingReason != null) {
                _closeDelivered = true;
                next = new SessionEvent(SessionEventKind.Closed, null, null, closingReason);
                return true;
            }

            next = OnFrame(((FrameRead.Decoded)read).Body);
            return true;
        }

        private SessionEvent OnFrame(byte[] body) {
            var codec = _codec ?? EnvelopeCodecRegistry.HelloCodec;
            var envelope = Decode(body, codec, out string decodeError);
            if (envelope == null) {
                _connection.Close(decodeError);
                _closeDelivered = true;
                return new SessionEvent(SessionEventKind.Closed, null, null, decodeError);
            }

            if (envelope.Type == ProtocolTypes.Ack) {
                if (envelope.ReplyTo.HasValue) {
                    _acks.CompleteAckFromReceiver(new ReceiverAck(envelope.ReplyTo.Value));
                }

                return new SessionEvent(SessionEventKind.PeerAck, null, null, null);
            }

            AckIfRequired(envelope, codec);

            if (envelope.Type == ProtocolTypes.Push) {
                return new SessionEvent(SessionEventKind.Push, envelope.Channel, envelope.Payload, null);
            }

            if (envelope.Type == ProtocolTypes.Reply || envelope.Type == ProtocolTypes.Err) {
                if (envelope.ReplyTo.HasValue) {
                    _replies.CompleteReplyFromReceiver(new ReceiverReply(envelope.ReplyTo.Value, envelope));
                }

                return ApplyAnswer(envelope);
            }

            _connection.Close(SocketCloseReasons.Io);
            _closeDelivered = true;
            return new SessionEvent(SessionEventKind.Closed, null, null, SocketCloseReasons.Io);
        }

        private SessionEvent ApplyAnswer(Envelope envelope) {
            string channel = null;
            if (envelope.ReplyTo.HasValue) {
                lock (_mapLock) {
                    if (_subscribeIds.TryGetValue(envelope.ReplyTo.Value, out channel)) {
                        _subscribeIds.Remove(envelope.ReplyTo.Value);
                    }
                }
            }

            if (envelope.Type == ProtocolTypes.Reply) {
                if (channel != null) {
                    _registry.MarkSnapshotReceived(channel);
                    return new SessionEvent(SessionEventKind.Snapshot, channel, envelope.Payload, null);
                }

                return new SessionEvent(SessionEventKind.Reply, null, envelope.Payload, null);
            }

            ErrorPayload errorPayload;
            var parsed = TryReadError(envelope.Payload, out errorPayload);
            if (channel != null) {
                _registry.MarkSubscribeFailed(channel);
                if (!parsed || !errorPayload.Retryable) {
                    lock (_mapLock) {
                        _permanentFailures.Add(channel);
                    }
                }
            }

            return new SessionEvent(SessionEventKind.ChannelFailed, channel, null, FormatChannelError(errorPayload));
        }

        private void AckIfRequired(Envelope envelope, IEnvelopeCodec codec) {
            if (!AckFactory.RequiresAck(envelope) || !envelope.Id.HasValue) {
                return;
            }

            // An ack has no id of its own. The peer does not ack it, so it is not tracked.
            // The peer may already have closed. A failed write closes the connection.
            // TryReadNext still returns the frame that required the ack.
            try {
                WriteEnvelope(AckFactory.CreateAck(envelope.Id.Value, envelope.V), codec);
            }
            catch (IOException) {
            }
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

        private static bool TryReadError(byte[] payload, out ErrorPayload error) {
            error = null;
            if (payload == null || payload.Length == 0) {
                return false;
            }

            try {
                error = JsonConvert.DeserializeObject<ErrorPayload>(Encoding.UTF8.GetString(payload), ErrorSettings);
                return error != null;
            }
            catch (DecoderFallbackException) {
                return false;
            }
            catch (JsonException) {
                return false;
            }
        }

        private static string FormatChannelError(ErrorPayload error) {
            if (error == null || string.IsNullOrEmpty(error.Code)) {
                return "sys/err";
            }

            if (string.IsNullOrEmpty(error.Message)) {
                return error.Code;
            }

            return error.Code + ": " + error.Message;
        }
    }
}
