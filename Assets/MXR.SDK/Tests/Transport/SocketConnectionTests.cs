using System;
using System.IO;

using NUnit.Framework;

namespace MXR.SDK.Transport.Tests {
    public class SocketConnectionTests {
        [Test]
        public void WriteFrame_WritesOneLengthPrefixedBody() {
            var stream = new MemoryStream();
            using (var connection = new SocketConnection(stream)) {
                var result = connection.WriteFrame(new byte[] { 0xAA, 0xBB });

                Assert.IsInstanceOf<FrameWrite.Written>(result);
                CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 2, 0xAA, 0xBB }, stream.ToArray());
                Assert.IsFalse(connection.IsClosed);
            }
        }

        [Test]
        public void WriteFrame_InvalidBodyThrowsWithoutClosingOrWriting() {
            var stream = new MemoryStream();
            using (var connection = new SocketConnection(stream)) {
                Assert.Throws<ArgumentNullException>(() => connection.WriteFrame(null));
                Assert.Throws<ArgumentException>(() => connection.WriteFrame(new byte[0]));

                Assert.AreEqual(0, stream.Length);
                Assert.IsInstanceOf<FrameWrite.Written>(connection.WriteFrame(new byte[] { 1 }));
            }
        }

        [Test]
        public void WriteFrame_AlreadyClosedReturnsOriginalReasonWithoutWriting() {
            var stream = new MemoryStream();
            using (var connection = new SocketConnection(stream)) {
                connection.Close("peer-eof");
                connection.Close("io");

                var result = connection.WriteFrame(new byte[] { 1 }) as FrameWrite.Closed;

                Assert.IsNotNull(result);
                Assert.AreEqual("peer-eof", result.Reason);
                Assert.IsEmpty(stream.ToArray());
            }
        }

        [TestCase(true, "epipe")]
        [TestCase(false, "io")]
        public void WriteFrame_PartialFailureClosesAndRejectsFurtherWrites(bool brokenPipe, string reason) {
            var error = brokenPipe ? new EpipeException(7, write: true) : new IOException("write failed");
            var stream = new FailingStream(error);
            using (var connection = new SocketConnection(stream)) {
                var failed = connection.WriteFrame(new byte[] { 1 }) as FrameWrite.Failed;

                Assert.IsNotNull(failed);
                Assert.AreSame(error, failed.Exception);
                Assert.IsFalse(stream.CanWrite);
                Assert.AreEqual(reason, connection.CloseReason);

                var closed = connection.WriteFrame(new byte[] { 2 }) as FrameWrite.Closed;
                Assert.IsNotNull(closed);
                Assert.AreEqual(reason, closed.Reason);
                Assert.AreEqual(1, stream.WriteCalls);
            }
        }

        sealed class FailingStream : MemoryStream {
            readonly IOException _error;
            public int WriteCalls { get; private set; }

            public FailingStream(IOException error) {
                _error = error;
            }

            public override void Write(byte[] buffer, int offset, int count) {
                WriteCalls++;
                base.Write(buffer, offset, 1);
                throw _error;
            }
        }
    }
}
