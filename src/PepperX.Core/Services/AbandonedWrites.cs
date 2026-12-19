namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;

    /// <summary>
    /// Writes that failed and could not be cleaned up because PostgreSQL did not answer. Each is tried again until PostgreSQL does.
    /// The janitor finds such a file by its intent row, but a crash of PostgreSQL can lose that row. When the node stops first, what
    /// is left here is lost, and the janitor does what it can. Thread-safe.
    /// </summary>
    internal sealed class AbandonedWrites
    {
        #region Internal-Members

        /// <summary>
        /// Writes that wait.
        /// </summary>
        internal int Count
        {
            get
            {
                lock (_Waiting)
                {
                    return _Waiting.Count;
                }
            }
        }

        #endregion

        #region Private-Members

        private const int _Most = 100000;
        // Failures in a row after which PostgreSQL is taken to be down still.
        private const int _Failures = 3;
        private const int _Attempts = 100;
        private static readonly TimeSpan _Longest = TimeSpan.FromSeconds(30);
        private readonly string _Header = "[AbandonedWrites] ";
        private readonly Func<string, string?, Task> _Abandon;
        private readonly LoggingModule? _Logging;
        private readonly TimeSpan _First;
        private readonly Queue<AbandonedWrite> _Waiting = new Queue<AbandonedWrite>();
        private bool _Running = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="abandon">Cleans up one write, given its extent identifier and its file's location.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="first">Wait before the first attempt, doubled after each failed pass up to 30 seconds. Default one second.</param>
        internal AbandonedWrites(Func<string, string?, Task> abandon, LoggingModule? logging, TimeSpan? first = null)
        {
            _Abandon = abandon ?? throw new ArgumentNullException(nameof(abandon));
            _Logging = logging;
            _First = first ?? TimeSpan.FromSeconds(1);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Clean up a write later.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="location">Location of its file, or null.</param>
        internal void Add(string extentId, string? location)
        {
            lock (_Waiting)
            {
                if (_Waiting.Count >= _Most) return;
                _Waiting.Enqueue(new AbandonedWrite(extentId, location));
                if (_Running) return;
                _Running = true;
            }
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(RunAsync);
            }
        }

        #endregion

        #region Private-Methods

        private async Task RunAsync()
        {
            TimeSpan wait = _First;
            while (true)
            {
                await Task.Delay(wait).ConfigureAwait(false);
                bool answered = await PassAsync().ConfigureAwait(false);
                wait = answered ? _First : TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, _Longest.Ticks));
                lock (_Waiting)
                {
                    if (_Waiting.Count > 0) continue;
                    _Running = false;
                    return;
                }
            }
        }

        // One attempt for each write that waits. False when PostgreSQL seems to be down still.
        private async Task<bool> PassAsync()
        {
            int left = Count;
            int failed = 0;
            for (; left > 0 && failed < _Failures; left--)
            {
                AbandonedWrite write;
                lock (_Waiting)
                {
                    write = _Waiting.Dequeue();
                }
                try
                {
                    await _Abandon(write.ExtentId, write.Location).ConfigureAwait(false);
                    failed = 0;
                }
                catch (ObjectDisposedException)
                {
                    // The node stops.
                    lock (_Waiting)
                    {
                        _Waiting.Clear();
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    failed++;
                    write.Attempts++;
                    if (write.Attempts >= _Attempts)
                    {
                        _Logging?.Warn(_Header + "gave up on extent " + write.ExtentId + ": " + ex.Message);
                        continue;
                    }
                    lock (_Waiting)
                    {
                        _Waiting.Enqueue(write);
                    }
                }
            }
            return failed < _Failures;
        }

        #endregion
    }
}
