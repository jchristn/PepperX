namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;

    /// <summary>
    /// Flushes a directory to disk. On POSIX systems an fsync of a file makes its contents durable but not its name:
    /// a file that was just created or renamed can be missing after a power loss until its directory is flushed too.
    /// Windows journals names with the file, so there this does nothing. This type is thread-safe.
    /// </summary>
    internal static class DirectorySync
    {
        #region Private-Members

        private const int _ReadOnly = 0;
        private const int _Interrupted = 4;
        private const int _InvalidArgument = 22;
        private const int _NotSupportedLinux = 95;
        private const int _NotSupportedMac = 45;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Flush a directory. A file system that cannot flush directories (some network mounts) is accepted; any other
        /// failure is an error, because the caller is about to acknowledge a write.
        /// </summary>
        /// <param name="path">Directory path.</param>
        /// <exception cref="IOException">The directory could not be opened or flushed.</exception>
        internal static void Flush(string path)
        {
            if (OperatingSystem.IsWindows()) return;

            int handle;
            do handle = OpenNative(path, _ReadOnly);
            while (handle < 0 && Marshal.GetLastPInvokeError() == _Interrupted);
            if (handle < 0) throw new IOException("Could not open directory '" + path + "' to flush it (errno " + Marshal.GetLastPInvokeError() + ").");

            try
            {
                int result;
                do result = FsyncNative(handle);
                while (result < 0 && Marshal.GetLastPInvokeError() == _Interrupted);
                if (result == 0) return;
                int error = Marshal.GetLastPInvokeError();
                if (error == _InvalidArgument || error == _NotSupportedLinux || error == _NotSupportedMac) return;
                throw new IOException("Could not flush directory '" + path + "' (errno " + error + ").");
            }
            finally
            {
                CloseNative(handle);
            }
        }

        #endregion

        #region Private-Methods

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        private static extern int OpenNative([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        private static extern int FsyncNative(int handle);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        private static extern int CloseNative(int handle);

        #endregion
    }
}
