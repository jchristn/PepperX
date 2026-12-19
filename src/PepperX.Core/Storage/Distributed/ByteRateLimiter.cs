namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Holds background work to a number of bytes per second, shared by all who use it.
    /// </summary>
    public sealed class ByteRateLimiter
    {
        private static readonly double _BurstSeconds = 0.25;
        private readonly Func<long> _BytesPerSecond;
        private readonly object _Lock = new object();
        private long _Next = Stopwatch.GetTimestamp();
        private long _Total = 0;

        /// <summary>
        /// Bytes that went through so far.
        /// </summary>
        public long TotalBytes
        {
            get
            {
                return Interlocked.Read(ref _Total);
            }
        }

        /// <summary>
        /// Instantiate the limiter.
        /// </summary>
        /// <param name="bytesPerSecond">Reads the limit, which may change.</param>
        public ByteRateLimiter(Func<long> bytesPerSecond)
        {
            _BytesPerSecond = bytesPerSecond ?? throw new ArgumentNullException(nameof(bytesPerSecond));
        }

        /// <summary>
        /// Wait until the bytes may be sent.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WaitAsync(long bytes, CancellationToken token = default)
        {
            long wait;
            lock (_Lock)
            {
                long now = Stopwatch.GetTimestamp();
                _Next = Math.Max(_Next, now - (long)(_BurstSeconds * Stopwatch.Frequency));
                wait = _Next - now;
                _Next += (long)((double)bytes / Math.Max(1, _BytesPerSecond()) * Stopwatch.Frequency);
            }
            Interlocked.Add(ref _Total, bytes);
            DistributedStorageTelemetry.CountJobBytes(bytes);
            if (wait > 0) await Task.Delay(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency), token).ConfigureAwait(false);
        }
    }
}
