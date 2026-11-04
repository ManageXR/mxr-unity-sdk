using System;
using System.IO;
using System.Threading;

using MXR.SDK.Protocol.Framing;

namespace MXR.SDK.Transport {
    /// <summary>
    /// Reads and writes length-prefixed frames over the underlying socket stream.
    /// EOF, inbound framing violations and I/O failures close the connection.
    /// </summary>
    internal sealed class SocketConnection : IDisposable {
        internal const string Err_Io = "io";
        private const string Err_Epipe = "epipe";
        private const string Err_EofMidFrame = "eof-mid-frame";
        private const string Err_EofBeforeHello = "eof-before-hello";
        private const string Err_PeerEof = "peer-eof";
        private const string Err_OversizeFrame = "oversize-frame";
        private const string Err_ZeroLengthBody = "zero-length-body";

        readonly Stream _stream;
        readonly FrameReader _frameReader;
        readonly object _writeLock = new object();
        bool _helloFinished;
        string _closeReason;

        internal bool IsClosed => CloseReason != null;
        internal string CloseReason => Volatile.Read(ref _closeReason);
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

        /// <summary>
        /// Writes one body as a frame. Invalid bodies throw before any I/O.
        /// </summary>
        internal FrameWrite WriteFrame(byte[] body) {
            return Write(FrameCodec.Encode(body));
        }

        private FrameWrite Write(byte[] bytes) {
            IOException failure;
            bool closeStream;
            lock (_writeLock) {
                if (IsClosed) {
                    return new FrameWrite.Closed(CloseReason);
                }

                try {
                    _stream.Write(bytes, 0, bytes.Length);
                    return new FrameWrite.Written();
                } catch (ObjectDisposedException) when (IsClosed) {
                    // A concurrent close interrupted the write.
                    return new FrameWrite.Closed(CloseReason);
                } catch (IOException ex) {
                    // Stop queued writers before releasing the lock: the frame may be partial.
                    closeStream = TryMarkClosed(FailureReason(ex));
                    failure = ex;
                }
            }

            if (closeStream) {
                CloseStream();
            }

            return new FrameWrite.Failed(failure);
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
            if (TryMarkClosed(reason)) {
                CloseStream();
            }
        }

        private bool TryMarkClosed(string reason) {
            // A null reason denotes an open connection.
            if (reason == null) {
                throw new ArgumentNullException(nameof(reason));
            }

            return Interlocked.CompareExchange(ref _closeReason, reason, null) == null;
        }

        /// <summary>
        /// Closes the stream. <see cref="LibcSocketStream.Close"/> shuts the fd down.
        /// </summary>
        public void Dispose() {
            if (IsDisposed) {
                return;
            }

            IsDisposed = true;
            CloseStream();
        }

        private void CloseStream() {
            try {
                _stream.Close();
            } catch (IOException) {
            }
        }

        private string EofReason(bool midFrame) {
            if (midFrame) {
                return Err_EofMidFrame;
            }

            return _helloFinished ? Err_PeerEof : Err_EofBeforeHello;
        }

        private string ViolationReason(FrameDecodeError error) {
            if (error == FrameDecodeError.OversizeFrame) {
                return Err_OversizeFrame;
            }

            return Err_ZeroLengthBody;
        }

        private string FailureReason(IOException exception) {
            if (exception is EpipeException) {
                return Err_Epipe;
            }

            return Err_Io;
        }
    }

    /// <summary>
    /// One outcome of <see cref="SocketConnection.WriteFrame"/>.
    /// </summary>
    internal abstract class FrameWrite {
        /// <summary>The local stream accepted the frame. This is not a peer acknowledgement.</summary>
        public sealed class Written : FrameWrite { }

        public sealed class Closed : FrameWrite {
            public Closed(string reason) {
                Reason = reason;
            }

            public string Reason { get; }
        }

        public sealed class Failed : FrameWrite {
            public Failed(IOException exception) {
                Exception = exception;
            }

            public IOException Exception { get; }
        }
    }
}
