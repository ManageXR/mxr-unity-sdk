using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace MXR.SDK.Protocol.Handshake {
    /// <summary>
    /// Builds client hello envelopes, reads server hello replies, and negotiates protocol version and payload format.
    /// </summary>
    public static class HandshakeNegotiator {
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        static readonly JsonSerializerSettings HelloPayloadSerializerSettings = new JsonSerializerSettings {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            MaxDepth = JsonEnvelopeCodec.MaxParseDepth
        };

        static HandshakeNegotiator() {
            // Json.NET constructs these by reflection.
            // The direct call keeps the constructor in a stripped player.
            _ = new ServerHelloWire();
            _ = new ErrorPayload();
        }

        /// <summary>
        /// Default client implementation label when none is supplied by the caller.
        /// </summary>
        public const string DefaultClientImpl = "mxr-unity-sdk/2.0.0";

        /// <summary>
        /// Builds the client hello payload for the first envelope on a new connection.
        /// </summary>
        public static HelloPayload CreateClientHello(string impl) {
            if (impl == null) {
                throw new ArgumentNullException(nameof(impl));
            }

            return new HelloPayload {
                Protocol = ProtocolVersion.Current,
                MinProtocol = ProtocolVersion.Current,
                Formats = new[] { JsonEnvelopeCodec.FormatName },
                Impl = impl
            };
        }

        /// <summary>
        /// Wraps a hello payload in a <see cref="ProtocolTypes.Hello"/> envelope.
        /// The hello exchange is always JSON on the wire.
        /// </summary>
        public static Envelope CreateClientHelloEnvelope(HelloPayload payload, long id, int v) {
            if (payload == null) {
                throw new ArgumentNullException(nameof(payload));
            }

            var payloadJson = JsonConvert.SerializeObject(payload, HelloPayloadSerializerSettings);
            var payloadBytes = StrictUtf8.GetBytes(payloadJson);

            return new Envelope {
                V = v,
                Type = ProtocolTypes.Hello,
                Id = id,
                Payload = payloadBytes
            };
        }

        /// <summary>
        /// Reads the server hello from the peer's answer to our hello.
        /// The hello payload is always JSON. Unknown payload fields are ignored.
        /// </summary>
        /// <param name="reply">Envelope the peer sent in answer to our hello.</param>
        /// <param name="hello">Server hello when this returns true.</param>
        /// <param name="error">Why the answer is not a usable server hello when this returns false.</param>
        public static bool TryReadServerHello(Envelope reply, out HelloPayload hello, out string error) {
            hello = null;
            error = null;

            if (reply == null) {
                throw new ArgumentNullException(nameof(reply));
            }

            if (reply.Type != ProtocolTypes.Reply) {
                error = $"Expected {ProtocolTypes.Reply} for hello, got '{reply.Type}'.";
                return false;
            }

            if (reply.Payload == null || reply.Payload.Length == 0) {
                error = "Server hello payload is empty.";
                return false;
            }

            ServerHelloWire wire;
            try {
                wire = DeserializeJson<ServerHelloWire>(reply.Payload);
            } catch (DecoderFallbackException ex) {
                error = $"Server hello payload is not valid UTF-8: {ex.Message}";
                return false;
            } catch (JsonException ex) {
                error = $"Server hello payload is not valid JSON: {ex.Message}";
                return false;
            }

            if (wire == null) {
                error = "Server hello payload is not a JSON object.";
                return false;
            }

            if (!wire.Protocol.HasValue) {
                error = "Server hello is missing 'protocol'.";
                return false;
            }

            if (!wire.MinProtocol.HasValue) {
                error = "Server hello is missing 'minProtocol'.";
                return false;
            }

            if (wire.Formats == null) {
                error = "Server hello is missing 'formats'.";
                return false;
            }

            if (wire.Protocol.Value < wire.MinProtocol.Value) {
                error = $"Server hello protocol {wire.Protocol.Value} is below minProtocol {wire.MinProtocol.Value}.";
                return false;
            }

            hello = new HelloPayload {
                Protocol = wire.Protocol.Value,
                MinProtocol = wire.MinProtocol.Value,
                Formats = wire.Formats,
                Impl = wire.Impl ?? string.Empty
            };
            return true;
        }

        /// <summary>
        /// Negotiates effective protocol version, payload format, and post-handshake codec.
        /// </summary>
        public static HandshakeResult Negotiate(HelloPayload client, HelloPayload server) {
            if (client == null) {
                throw new ArgumentNullException(nameof(client));
            }

            if (server == null) {
                throw new ArgumentNullException(nameof(server));
            }

            var effectiveProtocol = Math.Min(client.Protocol, server.Protocol);
            if (server.Protocol < server.MinProtocol) {
                return HandshakeResult.CreateIncompatible(
                    IncompatibilityReason.BadAdminAppHello,
                    $"Admin App hello protocol {server.Protocol} is below its minProtocol {server.MinProtocol}.");
            }

            if (effectiveProtocol < client.MinProtocol) {
                return HandshakeResult.CreateIncompatible(
                    IncompatibilityReason.AdminAppTooOld,
                    $"Admin App speaks protocol {server.Protocol}; this SDK requires at least {client.MinProtocol}. Update the Admin App.");
            }

            if (effectiveProtocol < server.MinProtocol) {
                return HandshakeResult.CreateIncompatible(
                    IncompatibilityReason.SdkTooOld,
                    $"This SDK speaks protocol {client.Protocol}; the Admin App requires at least {server.MinProtocol}. Update the SDK.");
            }

            if (!TrySelectFormat(client.Formats, server.Formats, out var selectedFormat, out var postHelloCodec)) {
                return HandshakeResult.CreateIncompatible(
                    IncompatibilityReason.NoCommonFormat,
                    $"No common payload format. SDK offers [{JoinFormats(client.Formats)}]; Admin App offers [{JoinFormats(server.Formats)}].");
            }

            return HandshakeResult.CreateCompatible(
                effectiveProtocol,
                selectedFormat,
                postHelloCodec);
        }

        static bool TrySelectFormat(
            IReadOnlyList<string> clientFormats,
            IReadOnlyList<string> serverFormats,
            out string selectedFormat,
            out IEnvelopeCodec codec
        ) {
            selectedFormat = null;
            codec = null;

            if (clientFormats == null || serverFormats == null || clientFormats.Count == 0 || serverFormats.Count == 0) {
                return false;
            }

            var serverFormatsSet = new HashSet<string>();
            foreach (var format in serverFormats) {
                if (format != null) {
                    serverFormatsSet.Add(format);
                }
            }

            foreach (var format in clientFormats) {
                if (format == null || !serverFormatsSet.Contains(format)) {
                    continue;
                }

                if (EnvelopeCodecRegistry.TryForFormat(format, out codec)) {
                    selectedFormat = format;
                    return true;
                }
            }

            return false;
        }

        static string JoinFormats(IReadOnlyList<string> formats) {
            return formats == null ? string.Empty : string.Join(", ", formats);
        }

        static T DeserializeJson<T>(byte[] payload) {
            using (var stream = new MemoryStream(payload, writable: false))
            using (var textReader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: false))
            using (var jsonReader = new JsonTextReader(textReader) { MaxDepth = JsonEnvelopeCodec.MaxParseDepth }) {
                var serializer = JsonSerializer.Create(HelloPayloadSerializerSettings);
                return serializer.Deserialize<T>(jsonReader);
            }
        }

        sealed class ServerHelloWire {
            // Json.NET uses these setters via reflection. These assignments keep them
            // in stripped players without adding a Unity reference for [Preserve].
            public ServerHelloWire() {
                Protocol = null;
                MinProtocol = null;
                Formats = null;
                Impl = null;
            }

            [JsonProperty("protocol")]
            public int? Protocol { get; set; }

            [JsonProperty("minProtocol")]
            public int? MinProtocol { get; set; }

            [JsonProperty("formats")]
            public string[] Formats { get; set; }

            [JsonProperty("impl")]
            public string Impl { get; set; }
        }
    }
}
