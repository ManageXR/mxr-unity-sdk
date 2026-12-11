using System;
using System.IO;

using MXR.SDK.Protocol.Framing;

namespace MXR.SDK.Transport {
    /// <summary>
    /// The stream under one <see cref="SocketSession"/>.
    /// Writes bytes and reads frames.
    /// <see cref="ReadFrame"/> outs a reason and closes on EOF, a protocol violation, and a failed read.
    /// A decoded frame leaves the connection open and outs a null reason.
    /// </summary>
    internal sealed class SocketConnection : IDisposable {
        readonly Stream _stream;
        readonly FrameReader _frameReader;
        readonly object _writeLock = new object();
        bool _helloFinished;

        internal bool IsClosed { get; private set; }
        internal string CloseReason { get; private set; }
        internal bool IsDisposed { get; private set; }

        internal SocketConnection(Stream stream) {
            if (stream == null) {
                throw new ArgumentNullException(nameof(stream));
            }

            _stream = stream;
            _frameReader = new FrameReader(stream);
        }

        internal void SetHelloFinished() {
            _helloFinished = true;
        }

        internal void Write(byte[] bytes) {
            IOException failure = null;
            lock (_writeLock) {
                if (IsClosed) {
                    return;
                }

                try {
                    _stream.Write(bytes, 0, bytes.Length);
                } catch (IOException ex) {
                    failure = ex;
                }
            }

            if (failure != null) {
                Close(FailureReason(failure));
                throw failure;
            }
        }

        internal FrameRead ReadFrame(out string closeReason) {
            closeReason = null;
            var read = _frameReader.ReadFrame();

            var eof = read as FrameRead.Eof;
            if (eof != null) {
                closeReason = EofReason(eof.MidFrame);
                Close(closeReason);
            }

            var violation = read as FrameRead.Violation;
            if (violation != null) {
                closeReason = ViolationReason(violation.Error);
                Close(closeReason);
            }

            var failed = read as FrameRead.Failed;
            if (failed != null) {
                closeReason = FailureReason(failed.Exception);
                Close(closeReason);
            }

            return read;
        }

        internal void Close(string reason) {
            if (IsClosed) {
                return;
            }

            IsClosed = true;
            CloseReason = reason;
            try {
                _stream.Close();
            } catch (IOException) {
            }
        }

        /// <summary>
        /// Closes the stream. <see cref="LibcSocketStream.Close"/> shuts the fd down.
        /// </summary>
        public void Dispose() {
            if (IsDisposed) {
                return;
            }

            IsDisposed = true;
            try {
                _stream.Close();
            } catch (IOException) {
            }
        }

        private string EofReason(bool midFrame) {
            if (midFrame) {
                return SocketCloseReasons.EofMidFrame;
            }

            return _helloFinished ? SocketCloseReasons.PeerEof : SocketCloseReasons.EofBeforeHello;
        }

        private string ViolationReason(FrameDecodeError error) {
            if (error == FrameDecodeError.OversizeFrame) {
                return SocketCloseReasons.OversizeFrame;
            }

            return SocketCloseReasons.ZeroLengthBody;
        }

        private string FailureReason(IOException exception) {
            if (exception is EpipeException) {
                return SocketCloseReasons.Epipe;
            }

            return SocketCloseReasons.Io;
        }
    }
}
