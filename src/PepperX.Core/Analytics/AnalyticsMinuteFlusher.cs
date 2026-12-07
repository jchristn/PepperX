namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Turns recorder drains into per-minute rollups and hands each completed minute to an
    /// <see cref="IAnalyticsMinuteConsumer"/>. A host calls <see cref="FlushAsync"/> every
    /// <c>Analytics.FlushIntervalSeconds</c>, ideally at the times <see cref="GetNextFlushUtc"/> returns, which
    /// include every minute boundary. The counts drained by a flush were recorded between the previous flush and
    /// this one, and are attributed to the minute containing that interval's midpoint; with flushes on minute
    /// boundaries, a record is misattributed only when it races the drain itself. A minute is complete, and
    /// handed over, as soon as a flush runs after it ends. Flushes are serialized with an async-aware gate.
    /// </summary>
    public sealed class AnalyticsMinuteFlusher : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Also hand the open minute to the consumer after every flush, with <c>IsComplete</c> false, so a store
        /// can keep open buckets current (Durable restart read-back, the query service's open point). Default false.
        /// </summary>
        public bool PublishOpenMinute { get; set; } = false;

        /// <summary>
        /// Most completed minutes kept while the consumer keeps failing; past it the oldest are dropped and
        /// counted in <see cref="DroppedMinutes"/>. Clamped to the range 1 to 10,080. Default 120.
        /// </summary>
        public int MaxPendingMinutes
        {
            get
            {
                return _MaxPendingMinutes;
            }
            set
            {
                _MaxPendingMinutes = Math.Clamp(value, 1, 10080);
            }
        }

        /// <summary>
        /// Completed minutes dropped because the consumer kept failing.
        /// </summary>
        public long DroppedMinutes
        {
            get
            {
                return Interlocked.Read(ref _DroppedMinutes);
            }
        }

        /// <summary>
        /// Completed minutes waiting for the consumer.
        /// </summary>
        public int PendingMinutes
        {
            get
            {
                lock (_PendingLock)
                {
                    return _Pending.Count;
                }
            }
        }

        /// <summary>
        /// Time of the most recent flush, UTC.
        /// </summary>
        public DateTime LastFlushUtc
        {
            get
            {
                return new DateTime(Interlocked.Read(ref _LastFlushTicks), DateTimeKind.Utc);
            }
        }

        #endregion

        #region Private-Members

        private readonly AnalyticsRecorder _Recorder;
        private readonly IAnalyticsMinuteConsumer _Consumer;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly object _PendingLock = new object();
        private readonly Queue<AnalyticsMinuteRollup> _Pending = new Queue<AnalyticsMinuteRollup>();
        private AnalyticsMinuteRollup? _Open = null;
        private DateTime _LastCompletedMinute = DateTime.MinValue;
        private long _LastFlushTicks;
        private long _DroppedMinutes = 0;
        private int _MaxPendingMinutes = 120;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a flusher.
        /// </summary>
        /// <param name="recorder">Recorder to drain.</param>
        /// <param name="consumer">Receiver of minutes.</param>
        /// <param name="startUtc">When recording started; the first flush's interval begins here. Default now.</param>
        public AnalyticsMinuteFlusher(AnalyticsRecorder recorder, IAnalyticsMinuteConsumer consumer, DateTime? startUtc = null)
        {
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
            _LastFlushTicks = ToUtc(startUtc ?? DateTime.UtcNow).Ticks;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Next flush time after <paramref name="nowUtc"/>: the next multiple of the interval within the minute, or
        /// the next minute boundary when that comes first, so every minute boundary gets a flush.
        /// </summary>
        /// <param name="nowUtc">Now, UTC.</param>
        /// <param name="intervalSeconds">Flush interval in seconds, 1 to 60.</param>
        /// <returns>Next flush time, UTC.</returns>
        public static DateTime GetNextFlushUtc(DateTime nowUtc, int intervalSeconds)
        {
            if (intervalSeconds < 1 || intervalSeconds > 60) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            DateTime now = ToUtc(nowUtc);
            DateTime minute = AnalyticsMinuteRollup.FloorToMinute(now);
            long intervalTicks = intervalSeconds * TimeSpan.TicksPerSecond;
            long intoMinute = now.Ticks - minute.Ticks;
            long next = (intoMinute / intervalTicks + 1) * intervalTicks;
            if (next > TimeSpan.TicksPerMinute) next = TimeSpan.TicksPerMinute;
            return new DateTime(minute.Ticks + next, DateTimeKind.Utc);
        }

        /// <summary>
        /// Drain the recorder into the open minute, complete every minute that has ended, and hand completed
        /// minutes (and, with <see cref="PublishOpenMinute"/>, the open minute) to the consumer.
        /// </summary>
        /// <param name="nowUtc">Now, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Requests drained by this flush.</returns>
        public async Task<long> FlushAsync(DateTime nowUtc, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            DateTime now = ToUtc(nowUtc);
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                long drained = DrainAndRoll(now, false);
                await DeliverAsync(token).ConfigureAwait(false);
                return drained;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Final flush at shutdown: drain, complete the open minute even though it has not ended, and hand
        /// everything to the consumer.
        /// </summary>
        /// <param name="nowUtc">Now, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Requests drained by this flush.</returns>
        public async Task<long> CompleteAsync(DateTime nowUtc, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            DateTime now = ToUtc(nowUtc);
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                long drained = DrainAndRoll(now, true);
                await DeliverAsync(token).ConfigureAwait(false);
                return drained;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Copy of the open minute, or null when none is open. Taken under the flush gate, so it never sees a
        /// half-applied drain.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A copy, or null.</returns>
        public async Task<AnalyticsMinuteRollup?> SnapshotOpenMinuteAsync(CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return _Open?.Clone();
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Release the flush gate. Does not flush; call <see cref="CompleteAsync"/> first.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Gate.Dispose();
        }

        #endregion

        #region Private-Methods

        private static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            if (value.Kind == DateTimeKind.Unspecified) return DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return value;
        }

        private long DrainAndRoll(DateTime now, bool completeOpen)
        {
            long lastTicks = Interlocked.Read(ref _LastFlushTicks);
            long attributionTicks = now.Ticks <= lastTicks ? now.Ticks : lastTicks + (now.Ticks - lastTicks) / 2;
            DateTime attributionMinute = AnalyticsMinuteRollup.FloorToMinute(new DateTime(attributionTicks, DateTimeKind.Utc));

            if (_Open is not null && attributionMinute > _Open.BucketUtc) Complete();
            if (_Open is null)
            {
                DateTime bucket = attributionMinute;
                if (_LastCompletedMinute != DateTime.MinValue && bucket <= _LastCompletedMinute) bucket = _LastCompletedMinute.AddMinutes(1);
                _Open = new AnalyticsMinuteRollup(bucket);
            }

            long drained = _Recorder.DrainInto(_Open);
            if (now.Ticks > lastTicks) Interlocked.Exchange(ref _LastFlushTicks, now.Ticks);

            if (completeOpen || AnalyticsMinuteRollup.FloorToMinute(now) > _Open.BucketUtc) Complete();
            return drained;
        }

        private void Complete()
        {
            if (_Open is null) return;
            _Open.IsComplete = true;
            _LastCompletedMinute = _Open.BucketUtc;
            lock (_PendingLock)
            {
                _Pending.Enqueue(_Open);
                while (_Pending.Count > _MaxPendingMinutes)
                {
                    _Pending.Dequeue();
                    Interlocked.Increment(ref _DroppedMinutes);
                }
            }
            _Open = null;
        }

        private async Task DeliverAsync(CancellationToken token)
        {
            while (true)
            {
                AnalyticsMinuteRollup? next;
                lock (_PendingLock)
                {
                    if (_Pending.Count == 0) break;
                    next = _Pending.Peek();
                }
                await _Consumer.WriteMinuteAsync(next, token).ConfigureAwait(false);
                lock (_PendingLock)
                {
                    if (_Pending.Count > 0 && ReferenceEquals(_Pending.Peek(), next)) _Pending.Dequeue();
                }
            }

            if (PublishOpenMinute && _Open is not null)
            {
                await _Consumer.WriteMinuteAsync(_Open, token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
