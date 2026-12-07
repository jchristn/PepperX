namespace Test.Shared
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Wait for a condition with a generous deadline instead of sleeping a fixed time and asserting once.
    /// Timing-sensitive tests (expiry evaluated against the PostgreSQL clock, background writers and sweepers)
    /// use it so they pass under load: the condition is checked until it holds, and a test only fails when it
    /// still does not hold after the deadline.
    /// </summary>
    public static class TestWait
    {
        /// <summary>
        /// Default deadline: 30 seconds.
        /// </summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Default interval between checks: 50 milliseconds.
        /// </summary>
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(50);

        /// <summary>
        /// Check an asynchronous condition until it holds or the deadline passes.
        /// </summary>
        /// <param name="condition">Condition.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="timeout">Deadline, default <see cref="DefaultTimeout"/>.</param>
        /// <returns>True when the condition held before the deadline.</returns>
        public static async Task<bool> UntilAsync(Func<Task<bool>> condition, CancellationToken token, TimeSpan? timeout = null)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            TimeSpan limit = timeout ?? DefaultTimeout;
            Stopwatch watch = Stopwatch.StartNew();
            while (true)
            {
                if (await condition().ConfigureAwait(false)) return true;
                if (watch.Elapsed >= limit) return false;
                await Task.Delay(DefaultInterval, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Check a synchronous condition until it holds or the deadline passes.
        /// </summary>
        /// <param name="condition">Condition.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="timeout">Deadline, default <see cref="DefaultTimeout"/>.</param>
        /// <returns>True when the condition held before the deadline.</returns>
        public static Task<bool> UntilAsync(Func<bool> condition, CancellationToken token, TimeSpan? timeout = null)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            return UntilAsync(() => Task.FromResult(condition()), token, timeout);
        }

        /// <summary>
        /// Wait until the local UTC clock has reached a time (used where the code under test reads the local clock).
        /// </summary>
        /// <param name="utc">UTC time to wait for.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task UntilUtcAsync(DateTime utc, CancellationToken token)
        {
            while (true)
            {
                TimeSpan remaining = utc - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) return;
                await Task.Delay(remaining + TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
            }
        }
    }
}
