using System;
using System.IO;

using MXR.SDK.Protocol.Framing;

namespace MXR.SDK.Transport {
    /// <summary>
    /// The <c>readFrame</c> / <c>append</c> / <c>consume</c> half of <c>SocketIpcTransport</c>.
    /// Returns each frame, EOF, a protocol violation, or a failed read.
    /// </summary>
    internal sealed class FrameReader {
        private readonly Stream _stream;
        private readonly byte[] _scratch = new byte[4096];
        private byte[] _pending = new byte[4096];
        private int _buffered;

        public FrameReader(Stream stream) {
            _stream = stream;
        }

        public FrameRead ReadFrame() {
            while (true) {
                if (_buffered > 0) {
                    var frame = FrameCodec.TryDecode(_pending, 0, _buffered);
                    if (frame.Status == FrameDecodeStatus.Violation) {
                        return new FrameRead.Violation(frame.Error);
                    }

                    if (frame.Status == FrameDecodeStatus.Decoded) {
                        Consume(frame.BytesConsumed);
                        return new FrameRead.Decoded(frame.Body);
                    }
                }

                int read;
                try {
                    read = _stream.Read(_scratch, 0, _scratch.Length);
                } catch (IOException ex) {
                    return new FrameRead.Failed(ex);
                }

                if (read <= 0) {
                    return new FrameRead.Eof(_buffered > 0);
                }

                Append(_scratch, read);
            }
        }

        private void Append(byte[] src, int length) {
            var needed = _buffered + length;
            if (needed > _pending.Length) {
                var grown = new byte[Math.Max(_pending.Length * 2, needed)];
                Buffer.BlockCopy(_pending, 0, grown, 0, _buffered);
                _pending = grown;
            }

            Buffer.BlockCopy(src, 0, _pending, _buffered, length);
            _buffered += length;
        }

        private void Consume(int length) {
            if (length >= _buffered) {
                _buffered = 0;
                return;
            }

            var rest = _buffered - length;
            Buffer.BlockCopy(_pending, length, _pending, 0, rest);
            _buffered = rest;
        }
    }

    /// <summary>
    /// One outcome of <see cref="FrameReader.ReadFrame"/>.
    /// <see cref="Decoded"/> and <see cref="Eof"/> match <c>SocketIpcTransport.FrameRead</c>.
    /// <see cref="Violation"/> and <see cref="Failed"/> are returned so the session can close.
    /// </summary>
    internal abstract class FrameRead {
        public sealed class Decoded : FrameRead {
            public Decoded(byte[] body) {
                Body = body;
            }

            public byte[] Body { get; }
        }

        public sealed class Eof : FrameRead {
            public Eof(bool midFrame) {
                MidFrame = midFrame;
            }

            public bool MidFrame { get; }
        }

        public sealed class Violation : FrameRead {
            public Violation(FrameDecodeError error) {
                Error = error;
            }

            public FrameDecodeError Error { get; }
        }

        public sealed class Failed : FrameRead {
            public Failed(IOException exception) {
                Exception = exception;
            }

            public IOException Exception { get; }
        }
    }
}
