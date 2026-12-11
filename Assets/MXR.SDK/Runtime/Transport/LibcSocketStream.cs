using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

[assembly: InternalsVisibleTo("com.mxr.unity.sdk.transport.tests")]

namespace MXR.SDK.Transport {
    /// <summary>
    /// <see cref="Stream"/> over a raw socket fd. Reads and writes go through libc.
    /// The fd is never wrapped in <see cref="FileStream"/> or <c>SafeFileHandle</c>.
    /// </summary>
    public sealed class LibcSocketStream : Stream {
        private const int EINTR = 4;
        private const int EPIPE = 32;
        private const int SHUT_RDWR = 2;

        private readonly int _fd;
        private readonly ILibc _libc;
        private int _closed;

        public LibcSocketStream(int fd)
            : this(fd, new LibcNative()) {
        }

        internal LibcSocketStream(int fd, ILibc libc) {
            if (libc == null) {
                throw new ArgumentNullException(nameof(libc));
            }

            _fd = fd;
            _libc = libc;
        }

        public override bool CanRead {
            get { return _closed == 0; }
        }

        public override bool CanSeek {
            get { return false; }
        }

        public override bool CanWrite {
            get { return _closed == 0; }
        }

        public override long Length {
            get { throw new NotSupportedException(); }
        }

        public override long Position {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override int Read(byte[] buffer, int offset, int count) {
            ThrowIfClosed();
            ValidateBuffer(buffer, offset, count);
            if (count == 0) {
                return 0;
            }

            GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                IntPtr ptr = new IntPtr(handle.AddrOfPinnedObject().ToInt64() + offset);
                while (true) {
                    ThrowIfClosed();
                    int errno;
                    int got = _libc.Read(_fd, ptr, new UIntPtr((uint)count), out errno);
                    if (got >= 0) {
                        return got;
                    }

                    if (errno == EINTR) {
                        continue;
                    }

                    if (errno == EPIPE) {
                        throw new EpipeException(_fd, write: false);
                    }

                    throw new IOException("libc read(fd=" + _fd + ") failed, errno=" + errno);
                }
            } finally {
                handle.Free();
            }
        }

        public override void Write(byte[] buffer, int offset, int count) {
            ThrowIfClosed();
            ValidateBuffer(buffer, offset, count);
            if (count == 0) {
                return;
            }

            GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try {
                long baseAddr = handle.AddrOfPinnedObject().ToInt64();
                int written = 0;
                while (written < count) {
                    ThrowIfClosed();
                    IntPtr ptr = new IntPtr(baseAddr + offset + written);
                    int errno;
                    int put = _libc.Write(_fd, ptr, new UIntPtr((uint)(count - written)), out errno);
                    if (put > 0) {
                        written += put;
                        continue;
                    }

                    // A zero return accepted nothing, so retrying it never finishes.
                    // The Admin App treats that as a broken pipe.
                    if (put == 0 || errno == EPIPE) {
                        throw new EpipeException(_fd, write: true);
                    }

                    if (errno == EINTR) {
                        continue;
                    }

                    throw new IOException("libc write(fd=" + _fd + ") failed, errno=" + errno);
                }
            } finally {
                handle.Free();
            }
        }

        /// <summary>
        /// Shuts both directions down, then closes the fd. Runs that pair once.
        /// <c>close</c> alone does not wake a thread blocked in <c>read</c>.
        /// </summary>
        public override void Close() {
            if (Interlocked.Exchange(ref _closed, 1) == 0) {
                _libc.Shutdown(_fd, SHUT_RDWR);
                _libc.Close(_fd);
            }

            base.Close();
        }

        public override void Flush() {
        }

        public override long Seek(long offset, SeekOrigin origin) {
            throw new NotSupportedException();
        }

        public override void SetLength(long value) {
            throw new NotSupportedException();
        }

        private void ThrowIfClosed() {
            if (Volatile.Read(ref _closed) != 0) {
                throw new ObjectDisposedException(nameof(LibcSocketStream));
            }
        }

        private static void ValidateBuffer(byte[] buffer, int offset, int count) {
            if (buffer == null) {
                throw new ArgumentNullException(nameof(buffer));
            }

            if (offset < 0) {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            if (count < 0) {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            if ((long)offset + count > buffer.Length) {
                throw new ArgumentException("Offset and count fall outside the buffer.");
            }
        }
    }
}
