namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
    using Microsoft.Win32.SafeHandles;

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

        /// <summary>
        /// Hand a file to the drive with a plain <c>fsync</c>, which on macOS leaves it in the cache of the drive.
        /// </summary>
        /// <param name="file">File.</param>
        /// <exception cref="IOException">The flush failed.</exception>
        internal static void Flush(SafeFileHandle file)
        {
            int result;
            do result = FsyncNative(file);
            while (result < 0 && Marshal.GetLastPInvokeError() == _Interrupted);
            if (result == 0) return;
            int error = Marshal.GetLastPInvokeError();
            if (error == _InvalidArgument || error == _NotSupportedMac) return;
            throw new IOException("Could not flush a file (errno " + error + ").");
        }

        /// <summary>
        /// Flush the content of a file whose size does not change.
        /// </summary>
        /// <param name="file">File.</param>
        /// <exception cref="IOException">The flush failed.</exception>
        internal static void FlushData(SafeFileHandle file)
        {
            if (!OperatingSystem.IsLinux())
            {
                RandomAccess.FlushToDisk(file);
                return;
            }
            int result;
            do result = FdatasyncNative(file);
            while (result < 0 && Marshal.GetLastPInvokeError() == _Interrupted);
            if (result < 0) throw new IOException("Could not flush a file (errno " + Marshal.GetLastPInvokeError() + ").");
        }

        /// <summary>
        /// Flush everything that was written to the file system of a directory (Linux).
        /// </summary>
        /// <param name="directory">Handle of the directory. The kernel reports through it every failed write since it was opened.</param>
        /// <exception cref="IOException">Something was not written.</exception>
        internal static void FlushFileSystem(int directory)
        {
            int result;
            do result = SyncfsNative(directory);
            while (result < 0 && Marshal.GetLastPInvokeError() == _Interrupted);
            if (result < 0) throw new IOException("Could not flush the file system (errno " + Marshal.GetLastPInvokeError() + ").");
        }

        /// <summary>
        /// Open a directory.
        /// </summary>
        /// <param name="path">Directory.</param>
        /// <returns>Handle for <see cref="FlushFileSystem"/> and <see cref="Close"/>.</returns>
        /// <exception cref="IOException">It cannot be opened.</exception>
        internal static int Open(string path)
        {
            int handle;
            do handle = OpenNative(path, _ReadOnly);
            while (handle < 0 && Marshal.GetLastPInvokeError() == _Interrupted);
            if (handle < 0) throw new IOException("Could not open directory '" + path + "' (errno " + Marshal.GetLastPInvokeError() + ").");
            return handle;
        }

        /// <summary>
        /// Close a directory.
        /// </summary>
        /// <param name="directory">Handle from <see cref="Open"/>.</param>
        internal static void Close(int directory)
        {
            CloseNative(directory);
        }

        #endregion

        #region Private-Methods

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        private static extern int OpenNative([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        private static extern int FsyncNative(int handle);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        private static extern int FsyncNative(SafeFileHandle handle);

        [DllImport("libc", EntryPoint = "fdatasync", SetLastError = true)]
        private static extern int FdatasyncNative(SafeFileHandle handle);

        [DllImport("libc", EntryPoint = "syncfs", SetLastError = true)]
        private static extern int SyncfsNative(int handle);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        private static extern int CloseNative(int handle);

        #endregion
    }
}
