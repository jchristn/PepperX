namespace PepperX.Core.Nfs
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Holds an NFS WRITE while the node's write-back buffer is full (<c>Files.WriteBackMaxBytes</c>), and sends it on as soon as the
    /// buffer drains. OpenNFS gives a host no way to answer <c>NFS3ERR_JUKEBOX</c> or <c>NFS4ERR_DELAY</c>, so the server waits
    /// in place of the client. The wait is shorter than the 60 seconds after which a client sends a request over TCP again; a write still
    /// refused after it is an I/O error.
    /// </summary>
    public static class NfsWriteWait
    {
        #region Public-Members

        /// <summary>
        /// Longest time a write is held.
        /// </summary>
        public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

        #endregion

        #region Private-Members

        private static readonly TimeSpan _FirstDelay = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan _LongestDelay = TimeSpan.FromSeconds(1);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a write, again and again while it is refused with <see cref="ApiErrorEnum.WriteBufferFull"/>, for at most
        /// <see cref="Longest"/>.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="write">The write. A refused one changed nothing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write's result.</returns>
        /// <exception cref="PepperXException">The buffer was still full at the end.</exception>
        public static async Task<T> RunAsync<T>(Func<Task<T>> write, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(write);
            long deadline = Environment.TickCount64 + (long)Longest.TotalMilliseconds;
            TimeSpan delay = _FirstDelay;
            while (true)
            {
                try
                {
                    return await write().ConfigureAwait(false);
                }
                catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.WriteBufferFull && Environment.TickCount64 + (long)delay.TotalMilliseconds < deadline)
                {
                }
                await Task.Delay(delay, token).ConfigureAwait(false);
                delay = delay * 2 < _LongestDelay ? delay * 2 : _LongestDelay;
            }
        }

        #endregion
    }
}
