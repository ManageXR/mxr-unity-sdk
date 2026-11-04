using System;
using System.Text;

using NUnit.Framework;

namespace MXR.SDK.Protocol.Tests {
    public class EnvelopeExtensionsTests {
        [Test]
        public void GetErrorPayload_ReadsCodeMessageAndRetryFlag() {
            var envelope = new Envelope {
                Type = ProtocolTypes.Err,
                Payload = Encoding.UTF8.GetBytes("{\"code\":\"state/busy\",\"message\":\"Try again\",\"retryable\":true}")
            };

            var error = envelope.GetErrorPayload();

            Assert.IsNotNull(error);
            Assert.AreEqual("state/busy", error.Code);
            Assert.AreEqual("Try again", error.Message);
            Assert.IsTrue(error.Retryable);
        }

        [TestCase(ProtocolTypes.Reply, "{\"code\":\"state/busy\"}")]
        [TestCase(ProtocolTypes.Err, null)]
        [TestCase(ProtocolTypes.Err, "")]
        [TestCase(ProtocolTypes.Err, "[]")]
        public void GetErrorPayload_NoReadableError_ReturnsNull(string type, string json) {
            var envelope = new Envelope {
                Type = type,
                Payload = json == null ? null : Encoding.UTF8.GetBytes(json)
            };

            Assert.IsNull(envelope.GetErrorPayload());
        }

        [Test]
        public void GetErrorPayload_InvalidUtf8_ReturnsNull() {
            var payload = Encoding.UTF8.GetBytes("{\"code\":\"X\"}");
            payload[Array.IndexOf(payload, (byte)'X')] = 0xff;
            var envelope = new Envelope { Type = ProtocolTypes.Err, Payload = payload };

            Assert.IsNull(envelope.GetErrorPayload());
        }

        [Test]
        public void GetErrorPayload_PastJsonDepthLimit_ReturnsNull() {
            var depth = JsonEnvelopeCodec.MaxParseDepth;
            var json = "{\"code\":\"sys/badHello\",\"extra\":" + new string('[', depth) + "0" + new string(']', depth) + "}";
            var envelope = new Envelope { Type = ProtocolTypes.Err, Payload = Encoding.UTF8.GetBytes(json) };

            Assert.IsNull(envelope.GetErrorPayload());
        }

        [TestCase("", "Try again", "sys/err")]
        [TestCase("state/busy", "", "state/busy")]
        [TestCase("state/busy", "Try again", "state/busy: Try again")]
        public void GetErrorString_UsesCodeAndOptionalMessage(string code, string message, string expected) {
            var error = new ErrorPayload { Code = code, Message = message };

            Assert.AreEqual(expected, error.GetErrorString());
        }

        [Test]
        public void GetErrorString_NullError_UsesGenericReason() {
            ErrorPayload error = null;

            Assert.AreEqual("sys/err", error.GetErrorString());
        }
    }
}
