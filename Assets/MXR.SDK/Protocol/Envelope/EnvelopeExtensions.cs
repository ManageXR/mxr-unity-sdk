using System.Runtime.CompilerServices;
using System.Text;

using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

[assembly: InternalsVisibleTo("com.mxr.unity.sdk")]

namespace MXR.SDK.Protocol {
    internal static class EnvelopeExtensions {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private static readonly JsonSerializerSettings ErrorSettings = new JsonSerializerSettings {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            MaxDepth = JsonEnvelopeCodec.MaxParseDepth
        };

        /// <summary>
        /// Reads a <c>sys/err</c> payload, or returns null if the envelope has no readable error payload.
        /// </summary>
        internal static ErrorPayload GetErrorPayload(this Envelope envelope) {
            if (envelope?.Type != ProtocolTypes.Err) {
                return null;
            }

            var payload = envelope.Payload;
            if (payload == null || payload.Length == 0) {
                return null;
            }

            try {
                return JsonConvert.DeserializeObject<ErrorPayload>(StrictUtf8.GetString(payload), ErrorSettings);
            } catch (DecoderFallbackException) {
                return null;
            } catch (JsonException) {
                return null;
            }
        }

        /// <summary>
        /// Formats the code and optional message, falling back to <c>sys/err</c> if the code is missing.
        /// </summary>
        internal static string GetErrorString(this ErrorPayload error) {
            if (error == null || string.IsNullOrEmpty(error.Code)) {
                return ProtocolTypes.Err;
            }

            if (string.IsNullOrEmpty(error.Message)) {
                return error.Code;
            }

            return error.Code + ": " + error.Message;
        }
    }
}
