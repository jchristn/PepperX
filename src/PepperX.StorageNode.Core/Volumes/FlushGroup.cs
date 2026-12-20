namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;
    using Microsoft.Win32.SafeHandles;

    /// <summary>
    /// Flushes files of one volume. On macOS a file that has to be on the disk needs <c>F_FULLFSYNC</c>, which makes the drive empty its whole cache and takes
    /// milliseconds. Each file and its directory are handed to the drive first, with <c>fsync</c>, and one <c>F_FULLFSYNC</c> that starts after that answers for all of them. On
    /// other systems each file is flushed by itself, because <c>fsync</c> is all that there is.
    /// </summary>
    internal sealed class FlushGroup
    {
        private readonly object _Lock = new object();
        private List<TaskCompletionSource> _Waiting = new List<TaskCompletionSource>();
        private SafeFileHandle? _Any = null;
        private bool _IsRunning = false;

        /// <summary>
        /// Flush a file and the directory that names it. Returns when both are on the disk.
        /// </summary>
        /// <param name="file">File. It stays open until the task has ended.</param>
        /// <param name="directory">Directory.</param>
        /// <exception cref="IOException">A flush failed. What was written may be lost, also when it is flushed again.</exception>
        internal async Task FlushAsync(SafeFileHandle file, string directory)
        {
            if (!OperatingSystem.IsMacOS())
            {
                await FlushThreads.RunAsync(() =>
                {
                    RandomAccess.FlushToDisk(file);
                    DirectorySync.Flush(directory);
                }).ConfigureAwait(false);
                return;
            }
            await FlushThreads.RunAsync(() =>
            {
                DirectorySync.Flush(file);
                DirectorySync.Flush(directory);
            }).ConfigureAwait(false);

            TaskCompletionSource done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool start;
            lock (_Lock)
            {
                _Waiting.Add(done);
                _Any ??= file;
                start = !_IsRunning;
                _IsRunning = true;
            }
            if (start) _ = FlushThreads.RunAsync(Empty);
            await done.Task.ConfigureAwait(false);
        }

        // Whoever is in the list has handed over everything before the flush begins. Who comes during a flush waits for the next one.
        private void Empty()
        {
            while (true)
            {
                List<TaskCompletionSource> batch;
                SafeFileHandle file;
                lock (_Lock)
                {
                    if (_Waiting.Count == 0)
                    {
                        _IsRunning = false;
                        return;
                    }
                    batch = _Waiting;
                    file = _Any!;
                    _Waiting = new List<TaskCompletionSource>();
                    _Any = null;
                }
                try
                {
                    RandomAccess.FlushToDisk(file);
                    foreach (TaskCompletionSource done in batch) done.TrySetResult();
                }
                catch (Exception e)
                {
                    // The drive does not say whose bytes it lost, so those who wait for the next flush are told too.
                    lock (_Lock)
                    {
                        batch.AddRange(_Waiting);
                        _Waiting = new List<TaskCompletionSource>();
                        _Any = null;
                    }
                    foreach (TaskCompletionSource done in batch) done.TrySetException(new IOException("The disk could not be flushed: " + e.Message, e));
                }
            }
        }
    }
}
