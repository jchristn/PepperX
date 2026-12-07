namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Settings;

    /// <summary>
    /// Per-node request recorder: the only analytics type the protocols call. Series handles are resolved once
    /// per operation with <see cref="GetSeries"/>; <see cref="Record"/> then picks the handle's status-class slot
    /// and the stripe for the current processor, and updates <c>int</c> bucket counts and <c>long</c> totals
    /// with <c>Interlocked</c>. Stripes are allocated the first time a slot is recorded on a given stripe and
    /// reused for the life of the recorder, so steady-state recording allocates nothing. While
    /// <see cref="Enabled"/> is false, <see cref="Record"/> is one volatile read and a return. A flusher drains
    /// the stripes with <see cref="DrainInto"/>; no count is lost, and a record that races a drain lands in the
    /// next one.
    /// </summary>
    public sealed class AnalyticsRecorder
    {
        #region Public-Members

        /// <summary>
        /// Operation name of the per-protocol overflow series, and container id of the overflow accumulator.
        /// </summary>
        public const string OtherName = "(other)";

        /// <summary>
        /// Operation name recorded for an empty or unknown operation (RESP commands not in the command table).
        /// </summary>
        public const string UnknownOperation = "(unknown)";

        /// <summary>
        /// Longest operation name kept (the <c>operation</c> column is <c>varchar(160)</c>); longer names are
        /// truncated when the series is registered.
        /// </summary>
        public const int MaxOperationLength = 160;

        /// <summary>
        /// Whether requests are recorded. Applied live; reading it is the whole cost of a disabled
        /// <see cref="Record"/>. Connection counters are kept either way, so they stay balanced.
        /// </summary>
        public bool Enabled
        {
            get
            {
                return _Enabled;
            }
            set
            {
                _Enabled = value;
            }
        }

        /// <summary>
        /// Most series, across protocols, excluding the per-protocol <c>(other)</c> series. Lowering it keeps
        /// existing series. Clamped to the range 100 to 100,000.
        /// </summary>
        public int MaxSeries
        {
            get
            {
                return Volatile.Read(ref _MaxSeries);
            }
            set
            {
                Volatile.Write(ref _MaxSeries, Math.Clamp(value, 100, 100000));
            }
        }

        /// <summary>
        /// Most container accumulators, across protocols, excluding the per-protocol <c>(other)</c> accumulator.
        /// Lowering it keeps existing accumulators. Clamped to the range 10 to 100,000.
        /// </summary>
        public int MaxContainers
        {
            get
            {
                return Volatile.Read(ref _MaxContainers);
            }
            set
            {
                Volatile.Write(ref _MaxContainers, Math.Clamp(value, 10, 100000));
            }
        }

        /// <summary>
        /// Stripes per status-class slot: a power of two from 1 to 64, fixed at construction.
        /// </summary>
        public int Stripes { get; }

        /// <summary>
        /// Series registered, excluding the <c>(other)</c> series.
        /// </summary>
        public int SeriesCount
        {
            get
            {
                return Volatile.Read(ref _SeriesCount);
            }
        }

        /// <summary>
        /// Container accumulators registered, excluding the <c>(other)</c> accumulators.
        /// </summary>
        public int ContainerCount
        {
            get
            {
                return Volatile.Read(ref _ContainerCount);
            }
        }

        /// <summary>
        /// Series requests refused by the series cap and sent to <c>(other)</c>. Callers resolve each operation once,
        /// so this approximates the number of distinct series that overflowed.
        /// </summary>
        public long OverflowedSeries
        {
            get
            {
                return Interlocked.Read(ref _OverflowedSeries);
            }
        }

        /// <summary>
        /// Container requests refused by the container cap and sent to <c>(other)</c>.
        /// </summary>
        public long OverflowedContainers
        {
            get
            {
                return Interlocked.Read(ref _OverflowedContainers);
            }
        }

        /// <summary>
        /// Estimated heap bytes held by the recorder: handles, stripes, accumulators, and their indexes
        /// (<c>pepperx.analytics.recorder.bytes</c>).
        /// </summary>
        public long EstimatedBytes
        {
            get
            {
                return Interlocked.Read(ref _EstimatedBytes);
            }
        }

        #endregion

        #region Private-Members

        private const int ProtocolSlots = 7;
        private const long BaseBytes = 8192;
        private const long HandleBaseBytes = 48 + (24 + 3 * 8) + 64 + 16;

        private static readonly long _TicksPerMicrosecond = Stopwatch.Frequency % 1000000 == 0 ? Stopwatch.Frequency / 1000000 : 0;
        private static readonly double _MicrosecondsPerTick = 1000000.0 / Stopwatch.Frequency;

        private volatile bool _Enabled;
        private int _MaxSeries;
        private int _MaxContainers;
        private readonly int _StripeMask;

        private readonly object _RegistrationLock = new object();
        private readonly ConcurrentDictionary<string, AnalyticsSeriesHandle>[] _SeriesByProtocol;
        private readonly AnalyticsSeriesHandle?[] _OverflowSeries = new AnalyticsSeriesHandle?[ProtocolSlots];
        private AnalyticsSeriesHandle[] _Handles = new AnalyticsSeriesHandle[64];
        private int _HandleCount = 0;
        private int _SeriesCount = 0;

        private readonly ConcurrentDictionary<string, AnalyticsContainerHandle>[] _ContainersByProtocol;
        private readonly AnalyticsContainerHandle?[] _OverflowContainers = new AnalyticsContainerHandle?[ProtocolSlots];
        private AnalyticsContainerHandle[] _ContainerHandles = new AnalyticsContainerHandle[64];
        private int _ContainerHandleCount = 0;
        private int _ContainerCount = 0;

        private long _OverflowedSeries = 0;
        private long _OverflowedContainers = 0;
        private long _EstimatedBytes = BaseBytes;

        private readonly long[] _ConnectionsCurrent = new long[ProtocolSlots];
        private readonly long[] _ConnectionsPeak = new long[ProtocolSlots];
        private readonly long[] _ConnectionsOpened = new long[ProtocolSlots];
        private readonly long[] _ConnectionsClosed = new long[ProtocolSlots];

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a recorder from the analytics settings: <c>Enabled</c>, <c>MaxSeries</c>,
        /// <c>MaxContainers</c>, and <c>RecorderStripes</c>. The settings object is not kept.
        /// </summary>
        /// <param name="settings">Analytics settings.</param>
        public AnalyticsRecorder(AnalyticsSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Stripes = settings.ResolveRecorderStripes();
            _StripeMask = Stripes - 1;
            _Enabled = settings.Enabled;
            _MaxSeries = settings.MaxSeries;
            _MaxContainers = settings.MaxContainers;
            _SeriesByProtocol = new ConcurrentDictionary<string, AnalyticsSeriesHandle>[ProtocolSlots];
            _ContainersByProtocol = new ConcurrentDictionary<string, AnalyticsContainerHandle>[ProtocolSlots];
            for (int i = 0; i < ProtocolSlots; i++)
            {
                _SeriesByProtocol[i] = new ConcurrentDictionary<string, AnalyticsSeriesHandle>(StringComparer.Ordinal);
                _ContainersByProtocol[i] = new ConcurrentDictionary<string, AnalyticsContainerHandle>(StringComparer.Ordinal);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Convert a <see cref="Stopwatch"/> tick interval to whole microseconds. Negative intervals give 0.
        /// </summary>
        /// <param name="ticks">Interval in <see cref="Stopwatch"/> ticks.</param>
        /// <returns>Microseconds.</returns>
        public static long TicksToMicroseconds(long ticks)
        {
            if (ticks <= 0) return 0;
            if (_TicksPerMicrosecond > 0) return ticks / _TicksPerMicrosecond;
            return (long)(ticks * _MicrosecondsPerTick);
        }

        /// <summary>
        /// Apply the live analytics settings: <c>Enabled</c>, <c>MaxSeries</c>, and <c>MaxContainers</c>.
        /// <c>RecorderStripes</c> needs a restart.
        /// </summary>
        /// <param name="settings">Analytics settings.</param>
        public void ApplySettings(AnalyticsSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            MaxSeries = settings.MaxSeries;
            MaxContainers = settings.MaxContainers;
            Enabled = settings.Enabled;
        }

        /// <summary>
        /// Resolve the series of a protocol and operation, registering it when new. Resolve once per operation
        /// and keep the handle: a lookup of an existing series allocates nothing, but registration does. Past
        /// <see cref="MaxSeries"/>, new operations get the protocol's <c>(other)</c> series. An empty operation
        /// maps to <c>(unknown)</c>.
        /// </summary>
        /// <param name="protocol">Protocol; not <see cref="AnalyticsProtocolEnum.All"/>.</param>
        /// <param name="operation">Operation name.</param>
        /// <returns>The handle.</returns>
        public AnalyticsSeriesHandle GetSeries(AnalyticsProtocolEnum protocol, string? operation)
        {
            int p = ProtocolIndex(protocol);
            string name = String.IsNullOrEmpty(operation) ? UnknownOperation : operation;
            AnalyticsSeriesHandle? handle;
            if (_SeriesByProtocol[p].TryGetValue(name, out handle)) return handle;
            return RegisterSeries(protocol, p, name);
        }

        /// <summary>
        /// Resolve the accumulator of a container and protocol, registering it when new. Past
        /// <see cref="MaxContainers"/>, new containers get the protocol's <c>(other)</c> accumulator.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="protocol">Protocol; not <see cref="AnalyticsProtocolEnum.All"/>.</param>
        /// <returns>The handle.</returns>
        public AnalyticsContainerHandle GetContainer(string containerId, AnalyticsProtocolEnum protocol)
        {
            ArgumentException.ThrowIfNullOrEmpty(containerId);
            int p = ProtocolIndex(protocol);
            AnalyticsContainerHandle? handle;
            if (_ContainersByProtocol[p].TryGetValue(containerId, out handle)) return handle;
            return RegisterContainer(protocol, p, containerId);
        }

        /// <summary>
        /// Record one request. Allocation free after the stripe's first use; one volatile read when disabled.
        /// Times are <see cref="Stopwatch.GetTimestamp"/> values. When the first byte is not observed separately,
        /// pass <paramref name="endTicks"/> for it.
        /// </summary>
        /// <param name="series">Series handle from <see cref="GetSeries"/>.</param>
        /// <param name="statusClass">Outcome; out-of-range values count as <see cref="AnalyticsStatusClassEnum.ServerError"/>.</param>
        /// <param name="startTicks">Start timestamp.</param>
        /// <param name="firstByteTicks">First-byte timestamp, clamped between start and end.</param>
        /// <param name="endTicks">End timestamp.</param>
        /// <param name="bytesIn">Request bytes.</param>
        /// <param name="bytesOut">Response bytes.</param>
        public void Record(AnalyticsSeriesHandle series, AnalyticsStatusClassEnum statusClass, long startTicks, long firstByteTicks, long endTicks, long bytesIn, long bytesOut)
        {
            if (!_Enabled) return;
            if (series is null) return;

            uint slot = (uint)statusClass;
            if (slot > 2) slot = 2;
            AnalyticsStripe?[] stripes = series.Slots[slot];
            int index = Thread.GetCurrentProcessorId() & _StripeMask;
            AnalyticsStripe? stripe = Volatile.Read(ref stripes[index]);
            if (stripe is null) stripe = AllocateStripe(stripes, index);

            if (endTicks < startTicks) endTicks = startTicks;
            if (firstByteTicks < startTicks) firstByteTicks = startTicks;
            if (firstByteTicks > endTicks) firstByteTicks = endTicks;
            long ttfbUs = TicksToMicroseconds(firstByteTicks - startTicks);
            long totalUs = TicksToMicroseconds(endTicks - startTicks);
            if (bytesIn < 0) bytesIn = 0;
            if (bytesOut < 0) bytesOut = 0;

            int[] buckets = stripe.Buckets;
            Interlocked.Increment(ref buckets[AnalyticsStripe.TtfbOffset + AnalyticsHistogram.GetBucketIndex(ttfbUs)]);
            Interlocked.Increment(ref buckets[AnalyticsStripe.TotalOffset + AnalyticsHistogram.GetBucketIndex(totalUs)]);
            Interlocked.Increment(ref buckets[AnalyticsStripe.RequestSizeOffset + AnalyticsSizeHistogram.GetBucketIndex(bytesIn)]);
            Interlocked.Increment(ref buckets[AnalyticsStripe.ResponseSizeOffset + AnalyticsSizeHistogram.GetBucketIndex(bytesOut)]);

            long[] totals = stripe.Totals;
            if (bytesIn != 0)
            {
                Interlocked.Add(ref totals[AnalyticsStripe.BytesInCell], bytesIn);
                AnalyticsBucketHistogram.UpdateMax(ref totals[AnalyticsStripe.BytesInMaxCell], bytesIn);
            }
            if (bytesOut != 0)
            {
                Interlocked.Add(ref totals[AnalyticsStripe.BytesOutCell], bytesOut);
                AnalyticsBucketHistogram.UpdateMax(ref totals[AnalyticsStripe.BytesOutMaxCell], bytesOut);
            }
            Interlocked.Add(ref totals[AnalyticsStripe.TtfbSumCell], ttfbUs);
            AnalyticsBucketHistogram.UpdateMax(ref totals[AnalyticsStripe.TtfbMaxCell], ttfbUs);
            Interlocked.Add(ref totals[AnalyticsStripe.TotalSumCell], totalUs);
            AnalyticsBucketHistogram.UpdateMax(ref totals[AnalyticsStripe.TotalMaxCell], totalUs);
            Interlocked.Increment(ref totals[AnalyticsStripe.CountCell]);
        }

        /// <summary>
        /// Record one request against a container accumulator. Allocation free; one volatile read when disabled.
        /// </summary>
        /// <param name="container">Container handle from <see cref="GetContainer"/>.</param>
        /// <param name="statusClass">Outcome; anything but <see cref="AnalyticsStatusClassEnum.Success"/> counts as an error.</param>
        /// <param name="startTicks">Start timestamp.</param>
        /// <param name="endTicks">End timestamp.</param>
        /// <param name="bytesIn">Request bytes.</param>
        /// <param name="bytesOut">Response bytes.</param>
        public void RecordContainer(AnalyticsContainerHandle container, AnalyticsStatusClassEnum statusClass, long startTicks, long endTicks, long bytesIn, long bytesOut)
        {
            if (!_Enabled) return;
            if (container is null) return;
            RecordContainerCore(container, statusClass, startTicks, endTicks, bytesIn, bytesOut);
        }

        /// <summary>
        /// Record one request against a container by id: a dictionary lookup (allocation free once the container
        /// is registered), then <see cref="RecordContainer(AnalyticsContainerHandle, AnalyticsStatusClassEnum, long, long, long, long)"/>.
        /// </summary>
        /// <param name="containerId">Container id; nothing is recorded when null or empty.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="statusClass">Outcome.</param>
        /// <param name="startTicks">Start timestamp.</param>
        /// <param name="endTicks">End timestamp.</param>
        /// <param name="bytesIn">Request bytes.</param>
        /// <param name="bytesOut">Response bytes.</param>
        public void RecordContainer(string? containerId, AnalyticsProtocolEnum protocol, AnalyticsStatusClassEnum statusClass, long startTicks, long endTicks, long bytesIn, long bytesOut)
        {
            if (!_Enabled) return;
            if (String.IsNullOrEmpty(containerId)) return;
            RecordContainerCore(GetContainer(containerId, protocol), statusClass, startTicks, endTicks, bytesIn, bytesOut);
        }

        /// <summary>
        /// Count a connection opening. Kept whether or not recording is enabled.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        public void ConnectionOpened(AnalyticsProtocolEnum protocol)
        {
            int p = ProtocolIndex(protocol);
            long current = Interlocked.Increment(ref _ConnectionsCurrent[p]);
            Interlocked.Increment(ref _ConnectionsOpened[p]);
            AnalyticsBucketHistogram.UpdateMax(ref _ConnectionsPeak[p], current);
        }

        /// <summary>
        /// Count a connection closing. Kept whether or not recording is enabled.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        public void ConnectionClosed(AnalyticsProtocolEnum protocol)
        {
            int p = ProtocolIndex(protocol);
            Interlocked.Decrement(ref _ConnectionsCurrent[p]);
            Interlocked.Increment(ref _ConnectionsClosed[p]);
        }

        /// <summary>
        /// Connections of a protocol open now.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Count.</returns>
        public long GetConnectionCount(AnalyticsProtocolEnum protocol)
        {
            return Interlocked.Read(ref _ConnectionsCurrent[ProtocolIndex(protocol)]);
        }

        /// <summary>
        /// Take a protocol's connection counters and reset the interval ones: the peak restarts at the current
        /// count, and opens and closes restart at zero. Meant for the gauge sampler.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Snapshot.</returns>
        public AnalyticsConnectionSnapshot DrainConnections(AnalyticsProtocolEnum protocol)
        {
            int p = ProtocolIndex(protocol);
            long opened = Interlocked.Exchange(ref _ConnectionsOpened[p], 0);
            long closed = Interlocked.Exchange(ref _ConnectionsClosed[p], 0);
            long current = Interlocked.Read(ref _ConnectionsCurrent[p]);
            long peak = Interlocked.Exchange(ref _ConnectionsPeak[p], current);
            if (current > peak) peak = current;
            return new AnalyticsConnectionSnapshot(protocol, current, peak, opened, closed);
        }

        /// <summary>
        /// Move every count recorded since the previous drain into a minute's rows, zeroing the stripes with
        /// <c>Interlocked.Exchange</c>. Safe while other threads record: nothing is lost, and a record that
        /// races the drain is completed by the next one. Drains must not run concurrently into the same target.
        /// </summary>
        /// <param name="target">Minute to add to.</param>
        /// <returns>Requests drained.</returns>
        public long DrainInto(AnalyticsMinuteRollup target)
        {
            ArgumentNullException.ThrowIfNull(target);
            long drained = 0;

            int handleCount = Volatile.Read(ref _HandleCount);
            AnalyticsSeriesHandle[] handles = Volatile.Read(ref _Handles);
            for (int h = 0; h < handleCount; h++)
            {
                AnalyticsSeriesHandle handle = handles[h];
                for (int slot = 0; slot < 3; slot++)
                {
                    AnalyticsStripe?[] stripes = handle.Slots[slot];
                    AnalyticsSeriesRollup? row = null;
                    for (int s = 0; s < stripes.Length; s++)
                    {
                        AnalyticsStripe? stripe = Volatile.Read(ref stripes[s]);
                        if (stripe is null) continue;
                        long count = Interlocked.Exchange(ref stripe.Totals[AnalyticsStripe.CountCell], 0);
                        if (count == 0) continue;
                        if (row is null) row = target.GetOrAddSeries(handle.Protocol, handle.Operation, (AnalyticsStatusClassEnum)slot);
                        DrainStripe(stripe, row, count);
                        drained += count;
                    }
                }
            }

            int containerCount = Volatile.Read(ref _ContainerHandleCount);
            AnalyticsContainerHandle[] containers = Volatile.Read(ref _ContainerHandles);
            for (int c = 0; c < containerCount; c++)
            {
                AnalyticsContainerHandle handle = containers[c];
                long count = Interlocked.Exchange(ref handle.Totals[AnalyticsContainerHandle.CountCell], 0);
                if (count == 0) continue;
                AnalyticsContainerRollup row = target.GetOrAddContainer(handle.ContainerId, handle.Protocol);
                row.RequestCount += count;
                row.ErrorCount += Interlocked.Exchange(ref handle.Totals[AnalyticsContainerHandle.ErrorCell], 0);
                row.BytesIn += Interlocked.Exchange(ref handle.Totals[AnalyticsContainerHandle.BytesInCell], 0);
                row.BytesOut += Interlocked.Exchange(ref handle.Totals[AnalyticsContainerHandle.BytesOutCell], 0);
                int[] buckets = handle.TotalBuckets;
                for (int b = 0; b < buckets.Length; b++)
                {
                    if (Volatile.Read(ref buckets[b]) == 0) continue;
                    row.Total.AddBucket(b, Interlocked.Exchange(ref buckets[b], 0));
                }
                row.Total.AddTotals(
                    Interlocked.Exchange(ref handle.Totals[AnalyticsContainerHandle.TotalSumCell], 0),
                    Interlocked.Exchange(ref handle.Totals[AnalyticsContainerHandle.TotalMaxCell], 0));
            }

            return drained;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Allocate every stripe of every status-class slot of a series now rather than on first use. Lets the
        /// allocation tests measure steady state regardless of which processors the thread runs on.
        /// </summary>
        /// <param name="series">Series handle.</param>
        internal void AllocateAllStripes(AnalyticsSeriesHandle series)
        {
            ArgumentNullException.ThrowIfNull(series);
            for (int slot = 0; slot < 3; slot++)
            {
                AnalyticsStripe?[] stripes = series.Slots[slot];
                for (int s = 0; s < stripes.Length; s++)
                {
                    if (Volatile.Read(ref stripes[s]) is null) AllocateStripe(stripes, s);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static int ProtocolIndex(AnalyticsProtocolEnum protocol)
        {
            int p = (int)protocol;
            if (p < 1 || p >= ProtocolSlots) throw new ArgumentOutOfRangeException(nameof(protocol), "A concrete protocol is required.");
            return p;
        }

        private static long StringBytes(string value)
        {
            return (22 + 2L * value.Length + 7) & ~7L;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private AnalyticsStripe AllocateStripe(AnalyticsStripe?[] stripes, int index)
        {
            AnalyticsStripe created = new AnalyticsStripe();
            AnalyticsStripe? existing = Interlocked.CompareExchange(ref stripes[index], created, null);
            if (existing is not null) return existing;
            Interlocked.Add(ref _EstimatedBytes, AnalyticsStripe.EstimatedBytes);
            return created;
        }

        private void RecordContainerCore(AnalyticsContainerHandle container, AnalyticsStatusClassEnum statusClass, long startTicks, long endTicks, long bytesIn, long bytesOut)
        {
            if (endTicks < startTicks) endTicks = startTicks;
            long totalUs = TicksToMicroseconds(endTicks - startTicks);
            long[] totals = container.Totals;
            Interlocked.Increment(ref container.TotalBuckets[AnalyticsHistogram.GetBucketIndex(totalUs)]);
            if (statusClass != AnalyticsStatusClassEnum.Success) Interlocked.Increment(ref totals[AnalyticsContainerHandle.ErrorCell]);
            if (bytesIn > 0) Interlocked.Add(ref totals[AnalyticsContainerHandle.BytesInCell], bytesIn);
            if (bytesOut > 0) Interlocked.Add(ref totals[AnalyticsContainerHandle.BytesOutCell], bytesOut);
            Interlocked.Add(ref totals[AnalyticsContainerHandle.TotalSumCell], totalUs);
            AnalyticsBucketHistogram.UpdateMax(ref totals[AnalyticsContainerHandle.TotalMaxCell], totalUs);
            Interlocked.Increment(ref totals[AnalyticsContainerHandle.CountCell]);
        }

        private static void DrainStripe(AnalyticsStripe stripe, AnalyticsSeriesRollup row, long count)
        {
            long[] totals = stripe.Totals;
            int[] buckets = stripe.Buckets;
            row.RequestCount += count;

            for (int b = 0; b < AnalyticsStripe.BucketCells; b++)
            {
                if (Volatile.Read(ref buckets[b]) == 0) continue;
                long c = Interlocked.Exchange(ref buckets[b], 0);
                if (b < AnalyticsStripe.TotalOffset) row.Ttfb.AddBucket(b, c);
                else if (b < AnalyticsStripe.RequestSizeOffset) row.Total.AddBucket(b - AnalyticsStripe.TotalOffset, c);
                else if (b < AnalyticsStripe.ResponseSizeOffset) row.RequestSize.AddBucket(b - AnalyticsStripe.RequestSizeOffset, c);
                else row.ResponseSize.AddBucket(b - AnalyticsStripe.ResponseSizeOffset, c);
            }

            long bytesIn = Interlocked.Exchange(ref totals[AnalyticsStripe.BytesInCell], 0);
            long bytesOut = Interlocked.Exchange(ref totals[AnalyticsStripe.BytesOutCell], 0);
            row.BytesIn += bytesIn;
            row.BytesOut += bytesOut;
            row.RequestSize.AddTotals(bytesIn, Interlocked.Exchange(ref totals[AnalyticsStripe.BytesInMaxCell], 0));
            row.ResponseSize.AddTotals(bytesOut, Interlocked.Exchange(ref totals[AnalyticsStripe.BytesOutMaxCell], 0));
            row.Ttfb.AddTotals(
                Interlocked.Exchange(ref totals[AnalyticsStripe.TtfbSumCell], 0),
                Interlocked.Exchange(ref totals[AnalyticsStripe.TtfbMaxCell], 0));
            row.Total.AddTotals(
                Interlocked.Exchange(ref totals[AnalyticsStripe.TotalSumCell], 0),
                Interlocked.Exchange(ref totals[AnalyticsStripe.TotalMaxCell], 0));
        }

        private AnalyticsSeriesHandle RegisterSeries(AnalyticsProtocolEnum protocol, int p, string name)
        {
            lock (_RegistrationLock)
            {
                AnalyticsSeriesHandle? existing;
                if (_SeriesByProtocol[p].TryGetValue(name, out existing)) return existing;

                if (_SeriesCount >= MaxSeries)
                {
                    Interlocked.Increment(ref _OverflowedSeries);
                    AnalyticsSeriesHandle? overflow = _OverflowSeries[p];
                    if (overflow is null)
                    {
                        overflow = AddHandle(protocol, OtherName, true);
                        _OverflowSeries[p] = overflow;
                    }
                    return overflow;
                }

                if (name.Length > MaxOperationLength)
                {
                    name = name.Substring(0, MaxOperationLength);
                    if (_SeriesByProtocol[p].TryGetValue(name, out existing)) return existing;
                }

                AnalyticsSeriesHandle handle = AddHandle(protocol, name, false);
                _SeriesByProtocol[p][name] = handle;
                Volatile.Write(ref _SeriesCount, _SeriesCount + 1);
                return handle;
            }
        }

        private AnalyticsSeriesHandle AddHandle(AnalyticsProtocolEnum protocol, string name, bool isOverflow)
        {
            AnalyticsSeriesHandle handle = new AnalyticsSeriesHandle(_HandleCount, protocol, name, isOverflow, Stripes);
            AnalyticsSeriesHandle[] handles = _Handles;
            if (_HandleCount == handles.Length)
            {
                AnalyticsSeriesHandle[] grown = new AnalyticsSeriesHandle[handles.Length * 2];
                Array.Copy(handles, grown, handles.Length);
                Interlocked.Add(ref _EstimatedBytes, 8L * handles.Length);
                Volatile.Write(ref _Handles, grown);
                handles = grown;
            }
            handles[_HandleCount] = handle;
            Volatile.Write(ref _HandleCount, _HandleCount + 1);
            Interlocked.Add(ref _EstimatedBytes, HandleBaseBytes + 3L * (24 + 8L * Stripes) + StringBytes(name));
            return handle;
        }

        private AnalyticsContainerHandle RegisterContainer(AnalyticsProtocolEnum protocol, int p, string containerId)
        {
            lock (_RegistrationLock)
            {
                AnalyticsContainerHandle? existing;
                if (_ContainersByProtocol[p].TryGetValue(containerId, out existing)) return existing;

                if (_ContainerCount >= MaxContainers)
                {
                    Interlocked.Increment(ref _OverflowedContainers);
                    AnalyticsContainerHandle? overflow = _OverflowContainers[p];
                    if (overflow is null)
                    {
                        overflow = AddContainerHandle(protocol, OtherName, true);
                        _OverflowContainers[p] = overflow;
                    }
                    return overflow;
                }

                AnalyticsContainerHandle handle = AddContainerHandle(protocol, containerId, false);
                _ContainersByProtocol[p][containerId] = handle;
                Volatile.Write(ref _ContainerCount, _ContainerCount + 1);
                return handle;
            }
        }

        private AnalyticsContainerHandle AddContainerHandle(AnalyticsProtocolEnum protocol, string containerId, bool isOverflow)
        {
            AnalyticsContainerHandle handle = new AnalyticsContainerHandle(containerId, protocol, isOverflow);
            AnalyticsContainerHandle[] handles = _ContainerHandles;
            if (_ContainerHandleCount == handles.Length)
            {
                AnalyticsContainerHandle[] grown = new AnalyticsContainerHandle[handles.Length * 2];
                Array.Copy(handles, grown, handles.Length);
                Interlocked.Add(ref _EstimatedBytes, 8L * handles.Length);
                Volatile.Write(ref _ContainerHandles, grown);
                handles = grown;
            }
            handles[_ContainerHandleCount] = handle;
            Volatile.Write(ref _ContainerHandleCount, _ContainerHandleCount + 1);
            Interlocked.Add(ref _EstimatedBytes, AnalyticsContainerHandle.EstimatedBytes + StringBytes(containerId));
            return handle;
        }

        #endregion
    }
}
