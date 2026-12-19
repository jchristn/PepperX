namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Runs blocking flushes (fsync) on threads of their own. A flush takes milliseconds and has no asynchronous form; on
    /// the thread pool, a few dozen at once take every worker and stall all other requests while the pool grows.
    /// Threads start as they are needed, up to a fixed number, and are background threads. This type is thread-safe.
    /// </summary>
    internal static class FlushThreads
    {
        #region Private-Members

        private const int _MaxThreads = 32;
        private static readonly BlockingCollection<FlushWork> _Queue = new BlockingCollection<FlushWork>();
        private static int _Threads = 0;
        private static int _Outstanding = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a blocking action on a flush thread.
        /// </summary>
        /// <param name="action">Action.</param>
        /// <returns>A task that completes, or fails, with the action.</returns>
        internal static Task RunAsync(Action action)
        {
            FlushWork work = new FlushWork(action);
            int outstanding = Interlocked.Increment(ref _Outstanding);
            _Queue.Add(work);
            int threads = Volatile.Read(ref _Threads);
            if (outstanding > threads && threads < _MaxThreads && Interlocked.CompareExchange(ref _Threads, threads + 1, threads) == threads)
            {
                Thread thread = new Thread(Work) { IsBackground = true, Name = "pepperx-flush" };
                thread.Start();
            }
            return work.Done.Task;
        }

        #endregion

        #region Private-Methods

        private static void Work()
        {
            foreach (FlushWork work in _Queue.GetConsumingEnumerable())
            {
                try
                {
                    work.Action();
                    Interlocked.Decrement(ref _Outstanding);
                    work.Done.TrySetResult();
                }
                catch (Exception ex)
                {
                    Interlocked.Decrement(ref _Outstanding);
                    work.Done.TrySetException(ex);
                }
            }
        }

        private sealed class FlushWork
        {
            internal Action Action { get; }

            internal TaskCompletionSource Done { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            internal FlushWork(Action action)
            {
                Action = action ?? throw new ArgumentNullException(nameof(action));
            }
        }

        #endregion
    }
}
