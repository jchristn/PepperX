namespace PepperX.Core.Storage.Disk
{
    using System;
    using System.IO;
    using System.Text;
    using PepperX.StorageNode.Core.Volumes;

    /// <summary>
    /// Replaces small files so that a crash or power loss leaves either the old content or the new content, never a
    /// truncated or empty file. The new content goes to a temporary file in the same directory, which is flushed to
    /// disk, renamed over the target, and then the directory itself is flushed so the rename survives too. Use it for
    /// files a process cannot rebuild, such as settings files holding generated keys. A target that cannot be renamed
    /// over, because it is a mount point (a file bind-mounted into a container), is rewritten in place and flushed
    /// instead; that write is durable once it returns but is not atomic. This type is thread-safe; two concurrent
    /// writers of one path each leave a complete file, and the last rename wins.
    /// </summary>
    public static class DurableFile
    {
        #region Public-Methods

        /// <summary>
        /// Write text to a file durably, creating the directory if needed (the new directory is flushed into its parent).
        /// The text is encoded as UTF-8 without a byte order mark.
        /// </summary>
        /// <param name="path">File path. Relative paths resolve against the current directory.</param>
        /// <param name="contents">Text to write. Null writes an empty file.</param>
        /// <param name="unixMode">On Linux and macOS, the permissions the file is created with, applied before any
        /// content is written so the content is never readable by others. Null uses the process default (umask).
        /// Ignored on Windows.</param>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null or empty.</exception>
        /// <exception cref="IOException">The file, its directory, or the rename could not be written or flushed.</exception>
        /// <exception cref="UnauthorizedAccessException">The process may not write the file or its directory.</exception>
        public static void WriteAllText(string path, string? contents, UnixFileMode? unixMode = null)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));

            string full = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(full) ?? throw new IOException("The path '" + full + "' has no directory.");
            EnsureDirectory(directory);

            string temp = Path.Combine(directory, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] bytes = new UTF8Encoding(false).GetBytes(contents ?? String.Empty);
            try
            {
                FileStreamOptions options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None
                };
                if (unixMode.HasValue && !OperatingSystem.IsWindows()) options.UnixCreateMode = unixMode.Value;

                using (FileStream stream = new FileStream(temp, options))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                try
                {
                    File.Move(temp, full, true);
                }
                catch (IOException) when (File.Exists(full))
                {
                    // The target is a mount point, such as a settings file bind-mounted into a container: Linux refuses
                    // to rename over it (EBUSY). It can only be rewritten in place, which is flushed but not atomic.
                    WriteInPlace(full, bytes);
                    return;
                }
            }
            finally
            {
                TryDelete(temp);
            }

            DirectorySync.Flush(directory);
        }

        #endregion

        #region Private-Methods

        private static void EnsureDirectory(string directory)
        {
            if (Directory.Exists(directory)) return;
            string? parent = Path.GetDirectoryName(directory);
            if (!String.IsNullOrEmpty(parent)) EnsureDirectory(parent);
            Directory.CreateDirectory(directory);
            if (!String.IsNullOrEmpty(parent)) DirectorySync.Flush(parent);
        }

        private static void WriteInPlace(string path, byte[] bytes)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                // Written before it is shortened: a crash between the two leaves the new content followed by a tail of
                // the old, rather than an empty file.
                stream.Write(bytes, 0, bytes.Length);
                stream.SetLength(bytes.Length);
                stream.Flush(true);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException)
            {
                // The temporary file is hidden and uniquely named; leaving it behind harms nothing.
            }
            catch (UnauthorizedAccessException)
            {
                // As above.
            }
        }

        #endregion
    }
}
