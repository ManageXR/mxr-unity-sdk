using System;
using System.Runtime.InteropServices;

namespace MXR.SDK.Transport {
    /// <summary>
    /// Production libc binding. <c>ssize_t</c> is <see cref="IntPtr"/> and <c>size_t</c> is <see cref="UIntPtr"/>
    /// so the same signatures match the 32-bit and 64-bit ABIs. Never call <c>setsockopt</c> on this fd.
    /// </summary>
    internal sealed class LibcNative : ILibc {
        /// <summary>
        /// Calls libc <c>read</c> and narrows the <c>ssize_t</c> result to <see cref="int"/>.
        /// <paramref name="errno"/> is the libc errno from <see cref="Marshal.GetLastWin32Error"/>.
        /// A non-negative result is the byte count, and 0 is EOF. A negative result is failure.
        /// </summary>
        public int Read(int fd, IntPtr buf, UIntPtr count, out int errno) {
            IntPtr result = read(fd, buf, count);
            errno = Marshal.GetLastWin32Error();
            return (int)result.ToInt64();
        }

        /// <summary>
        /// Calls libc <c>write</c> and narrows the <c>ssize_t</c> result to <see cref="int"/>.
        /// <paramref name="errno"/> is the libc errno from <see cref="Marshal.GetLastWin32Error"/>.
        /// A non-negative result is the number of bytes accepted, which may be short of <paramref name="count"/>.
        /// A negative result is failure.
        /// </summary>
        public int Write(int fd, IntPtr buf, UIntPtr count, out int errno) {
            IntPtr result = write(fd, buf, count);
            errno = Marshal.GetLastWin32Error();
            return (int)result.ToInt64();
        }

        /// <summary>
        /// Calls libc <c>shutdown</c>. <paramref name="how"/> selects which directions to shut down.
        /// Returns 0 on success and -1 on failure.
        /// </summary>
        public int Shutdown(int fd, int how) {
            return shutdown(fd, how);
        }

        /// <summary>
        /// Calls libc <c>close</c> and releases <paramref name="fd"/>.
        /// Returns 0 on success and -1 on failure.
        /// </summary>
        public int Close(int fd) {
            return libc_close(fd);
        }

        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr read(int fd, IntPtr buf, UIntPtr count);

        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr write(int fd, IntPtr buf, UIntPtr count);

        [DllImport("libc", SetLastError = true)]
        private static extern int shutdown(int sockfd, int how);

        [DllImport("libc", SetLastError = true, EntryPoint = "close")]
        private static extern int libc_close(int fd);
    }
}
