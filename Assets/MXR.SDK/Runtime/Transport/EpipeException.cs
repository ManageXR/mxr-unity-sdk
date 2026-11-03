using System.IO;

namespace MXR.SDK.Transport {
    /// <summary>
    /// libc returned EPIPE, or a write accepted zero bytes.
    /// The Admin App treats a zero-length write as a broken pipe.
    /// </summary>
    public sealed class EpipeException : IOException {
        /// <summary>
        /// Creates an exception for a broken pipe on <paramref name="fd"/>.
        /// </summary>
        public EpipeException(int fd, bool write)
            : base("Broken pipe on fd " + fd + " during " + (write ? "write" : "read") + ".") {
            Fd = fd;
        }

        /// <summary>
        /// Socket fd the failed libc call used.
        /// </summary>
        public int Fd { get; }
    }
}
