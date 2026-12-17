namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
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

        /// <summary>
        /// Whether keys are captured (top keys and slow requests). Applied live from <c>Analytics.CaptureKeys</c>.
        /// </summary>
        public bool CaptureKeys
        {
            get
            {
                return _CaptureKeys;
            }
            set
            {
                _CaptureKeys = value;
            }
        }

        /// <summary>
        /// Whether client names are counted. Applied live from <c>Analytics.CaptureClients</c>.
        /// </summary>
        public bool CaptureClients
        {
            get
            {
                return _CaptureClients;
            }
            set
            {
                _CaptureClients = value;
            }
        }

        /// <summary>
        /// One request in this many is offered to the top-key sketches (<c>Analytics.KeySampleRate</c>).
        /// </summary>
        public int KeySampleRate
        {
            get
            {
                return _KeySampleRate;
            }
            set
            {
                _KeySampleRate = Math.Clamp(value, 1, 1000000);
            }
        }

        /// <summary>
        /// Keys reported per container (<c>Analytics.TopKeysPerContainer</c>); the sketches track four times as many.
        /// </summary>
        public int TopKeysPerContainer
        {
            get
            {
                return _TopKeysPerContainer;
            }
            set
            {
                _TopKeysPerContainer = Math.Clamp(value, 8, 1024);
            }
        }

        /// <summary>
        /// Total time at or above which a request is captured as slow (<c>Analytics.SlowRequestThresholdMs</c>).
        /// </summary>
        public int SlowRequestThresholdMs
        {
            get
            {
                return _SlowRequestThresholdMs;
            }
            set
            {
                _SlowRequestThresholdMs = Math.Clamp(value, 1, 600000);
                Volatile.Write(ref _SlowThresholdTicks, (long)(_SlowRequestThresholdMs * (Stopwatch.Frequency / 1000.0)));
            }
        }

        /// <summary>
        /// Most slow requests captured per minute on this node; 0 disables capture (<c>Analytics.SlowRequestMaxPerMinute</c>).
        /// </summary>
        public int SlowRequestMaxPerMinute
        {
            get
            {
                return _SlowRequestMaxPerMinute;
            }
            set
            {
                _SlowRequestMaxPerMinute = Math.Clamp(value, 0, 10000);
            }
        }

        /// <summary>
        /// Slow requests dropped by the per-minute limit since start.
        /// </summary>
        public long DroppedSlowRequests
        {
            get
            {
                return Interlocked.Read(ref _DroppedSlowRequests);
            }
        }

        /// <summary>
        /// Distinct values counted per kind and protocol before new values go to <c>(other)</c>: status codes and
        /// error kinds 64, clients 32, operation status codes and script commands 512.
        /// </summary>
        public static int GetDimensionCap(AnalyticsDimensionKindEnum kind)
        {
            switch (kind)
            {
                case AnalyticsDimensionKindEnum.Client: return 32;
                case AnalyticsDimensionKindEnum.OperationStatusCode: return 512;
                case AnalyticsDimensionKindEnum.ScriptCommand: return 512;
                default: return 64;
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
        private readonly ConcurrentDictionary<string, AnalyticsContainerHandle>.AlternateLookup<ReadOnlySpan<char>>[] _ContainerLookups;
        private readonly AnalyticsContainerHandle?[] _OverflowContainers = new AnalyticsContainerHandle?[ProtocolSlots];
        private AnalyticsContainerHandle[] _ContainerHandles = new AnalyticsContainerHandle[64];
        private int _ContainerHandleCount = 0;
        private int _ContainerCount = 0;

        private long _OverflowedSeries = 0;
        private long _OverflowedContainers = 0;
        private long _EstimatedBytes = BaseBytes;

        private readonly ConcurrentDictionary<AnalyticsRollupKey, AnalyticsDimensionCell> _DimensionsByKey = new ConcurrentDictionary<AnalyticsRollupKey, AnalyticsDimensionCell>();
        private readonly ConcurrentDictionary<long, AnalyticsDimensionCell[]> _OperationStatusCells = new ConcurrentDictionary<long, AnalyticsDimensionCell[]>();
        private readonly int[] _DimensionValueCounts = new int[5 * ProtocolSlots];
        private AnalyticsDimensionCell[] _DimensionCells = new AnalyticsDimensionCell[64];
        private int _DimensionCellCount = 0;
        private readonly ConcurrentDictionary<string, SpaceSavingSketch> _KeySketches = new ConcurrentDictionary<string, SpaceSavingSketch>(StringComparer.Ordinal);
        private readonly ConcurrentQueue<AnalyticsSlowRequest> _SlowRequests = new ConcurrentQueue<AnalyticsSlowRequest>();
        private int _SlowQueued = 0;
        private long _SlowMinute = 0;
        private int _SlowInMinute = 0;
        private long _DroppedSlowRequests = 0;
        private long _SlowThresholdTicks = long.MaxValue;
        private int _SlowRequestThresholdMs = 100;
        private int _SlowRequestMaxPerMinute = 60;
        private volatile bool _CaptureKeys = true;
        private volatile bool _CaptureClients = true;
        private int _KeySampleRate = 100;
        private int _TopKeysPerContainer = 32;
        private const int MaxQueuedSlowRequests = 10000;

        [ThreadStatic]
        private static int _KeySampleCounter;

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
            ApplyCaptureSettings(settings);
            _SeriesByProtocol = new ConcurrentDictionary<string, AnalyticsSeriesHandle>[ProtocolSlots];
            _ContainersByProtocol = new ConcurrentDictionary<string, AnalyticsContainerHandle>[ProtocolSlots];
            for (int i = 0; i < ProtocolSlots; i++)
            {
                _SeriesByProtocol[i] = new ConcurrentDictionary<string, AnalyticsSeriesHandle>(StringComparer.Ordinal);
                _ContainersByProtocol[i] = new ConcurrentDictionary<string, AnalyticsContainerHandle>(StringComparer.Ordinal);
            }
            _ContainerLookups = new ConcurrentDictionary<string, AnalyticsContainerHandle>.AlternateLookup<ReadOnlySpan<char>>[ProtocolSlots];
            for (int i = 0; i < ProtocolSlots; i++) _ContainerLookups[i] = _ContainersByProtocol[i].GetAlternateLookup<ReadOnlySpan<char>>();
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
            ApplyCaptureSettings(settings);
            Enabled = settings.Enabled;
        }

        /// <summary>
        /// Resolve the counter of a dimension value, registering it when new. Past the kind's cap
        /// (<see cref="GetDimensionCap"/>) new values share the <c>(other)</c> cell. A lookup of an existing value
        /// allocates nothing.
        /// </summary>
        /// <param name="kind">Kind of value.</param>
        /// <param name="protocol">Protocol; not <see cref="AnalyticsProtocolEnum.All"/>.</param>
        /// <param name="value">Value; empty maps to <c>unknown</c>.</param>
        /// <returns>The cell.</returns>
        public AnalyticsDimensionCell GetDimension(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, string? value)
        {
            int p = ProtocolIndex(protocol);
            string name = String.IsNullOrEmpty(value) ? "unknown" : value;
            if (name.Length > MaxOperationLength) name = name.Substring(0, MaxOperationLength);
            AnalyticsDimensionCell? cell;
            if (_DimensionsByKey.TryGetValue(new AnalyticsRollupKey(p, name, (int)kind), out cell)) return cell;
            return RegisterDimension(kind, protocol, p, name);
        }

        /// <summary>
        /// Count one request carrying a dimension value. One volatile read when disabled.
        /// </summary>
        /// <param name="cell">Cell from <see cref="GetDimension"/>.</param>
        public void RecordDimension(AnalyticsDimensionCell cell)
        {
            if (!_Enabled) return;
            if (cell is null) return;
            cell.Count.Increment();
        }

        /// <summary>
        /// Count one request carrying a dimension value, looked up by value.
        /// </summary>
        /// <param name="kind">Kind of value.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="value">Value.</param>
        /// <param name="count">How many requests carried it.</param>
        public void RecordDimension(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, string? value, long count = 1)
        {
            if (!_Enabled) return;
            if (kind == AnalyticsDimensionKindEnum.Client && !_CaptureClients) return;
            GetDimension(kind, protocol, value).Count.Add(count);
        }

        /// <summary>
        /// Count an HTTP-style status code for a series: always as a <see cref="AnalyticsDimensionKindEnum.StatusCode"/>
        /// of the protocol, and for codes of 400 and above also as an
        /// <see cref="AnalyticsDimensionKindEnum.OperationStatusCode"/> of the operation. Allocation free once the
        /// code has been seen for the series.
        /// </summary>
        /// <param name="series">Series handle.</param>
        /// <param name="statusCode">Status code.</param>
        public void RecordStatusCode(AnalyticsSeriesHandle series, int statusCode)
        {
            if (!_Enabled) return;
            if (series is null || statusCode <= 0 || statusCode > 999) return;
            long key = ((long)series.Id << 10) | (uint)statusCode;
            AnalyticsDimensionCell[]? cells;
            if (!_OperationStatusCells.TryGetValue(key, out cells)) cells = RegisterStatusCells(series, statusCode, key);
            for (int i = 0; i < cells.Length; i++) cells[i].Count.Increment();
        }

        /// <summary>
        /// Whether this request should offer its key to the top-key sketches: keys are captured, recording is on,
        /// and this is the thread's one request in <see cref="KeySampleRate"/>. A thread-static counter, no locks.
        /// </summary>
        /// <returns>True to sample.</returns>
        public bool ShouldSampleKey()
        {
            if (!_Enabled || !_CaptureKeys) return false;
            int rate = _KeySampleRate;
            if (rate <= 1) return true;
            int next = _KeySampleCounter + 1;
            if (next >= rate)
            {
                _KeySampleCounter = 0;
                return true;
            }
            _KeySampleCounter = next;
            return false;
        }

        /// <summary>
        /// Offer a sampled key of a container to its top-key sketch. Allocates (the sketch keeps a copy of a new
        /// key); call only when <see cref="ShouldSampleKey"/> said so. Past <see cref="MaxContainers"/> sketches,
        /// keys of new containers are dropped.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key bytes.</param>
        public void RecordKey(string? containerId, ReadOnlySpan<byte> key)
        {
            if (!_Enabled || !_CaptureKeys || String.IsNullOrEmpty(containerId)) return;
            SpaceSavingSketch? sketch;
            if (!_KeySketches.TryGetValue(containerId, out sketch))
            {
                if (_KeySketches.Count >= _MaxContainers) return;
                sketch = _KeySketches.GetOrAdd(containerId, new SpaceSavingSketch(SketchCapacity));
            }
            sketch.Offer(key);
        }

        /// <summary>
        /// Whether a request of this duration is slow and slow capture is on. Cheap: compare and return.
        /// </summary>
        /// <param name="startTicks">Start timestamp.</param>
        /// <param name="endTicks">End timestamp.</param>
        /// <returns>True when the request should be offered to <see cref="AddSlowRequest"/>.</returns>
        public bool IsSlow(long startTicks, long endTicks)
        {
            if (!_Enabled || _SlowRequestMaxPerMinute <= 0) return false;
            return endTicks - startTicks >= Volatile.Read(ref _SlowThresholdTicks);
        }

        /// <summary>
        /// Capture a slow request, subject to the per-minute limit. The key is dropped unless keys are captured.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>True when kept.</returns>
        public bool AddSlowRequest(AnalyticsSlowRequest request)
        {
            if (request is null || !_Enabled || _SlowRequestMaxPerMinute <= 0) return false;
            long minute = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
            long current = Interlocked.Read(ref _SlowMinute);
            if (current != minute && Interlocked.CompareExchange(ref _SlowMinute, minute, current) == current)
            {
                Interlocked.Exchange(ref _SlowInMinute, 0);
            }
            if (Interlocked.Increment(ref _SlowInMinute) > _SlowRequestMaxPerMinute || Volatile.Read(ref _SlowQueued) >= MaxQueuedSlowRequests)
            {
                Interlocked.Increment(ref _DroppedSlowRequests);
                return false;
            }
            if (!_CaptureKeys) request.ObjectKey = null;
            if (!_CaptureClients) request.Client = null;
            if (String.IsNullOrEmpty(request.Id)) request.Id = "slw_" + Guid.NewGuid().ToString("N");
            _SlowRequests.Enqueue(request);
            Interlocked.Increment(ref _SlowQueued);
            return true;
        }

        /// <summary>
        /// Move every captured slow request into a list.
        /// </summary>
        /// <param name="target">List to add to.</param>
        /// <returns>Requests moved.</returns>
        public int DrainSlowRequests(List<AnalyticsSlowRequest> target)
        {
            ArgumentNullException.ThrowIfNull(target);
            int moved = 0;
            AnalyticsSlowRequest? next;
            while (_SlowRequests.TryDequeue(out next))
            {
                Interlocked.Decrement(ref _SlowQueued);
                target.Add(next);
                moved++;
            }
            return moved;
        }

        /// <summary>
        /// Whether an operation name is a known series of a protocol.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation.</param>
        /// <returns>True when registered.</returns>
        public bool HasSeries(AnalyticsProtocolEnum protocol, string operation)
        {
            return _SeriesByProtocol[ProtocolIndex(protocol)].ContainsKey(operation);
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
        /// Resolve the accumulator of a container and protocol from the characters of its id, registering it when
        /// new. A lookup of an existing container allocates nothing (the id string is built only on registration),
        /// so a caller that slices the id out of a path does not allocate per request.
        /// </summary>
        /// <param name="containerId">Container id; not empty.</param>
        /// <param name="protocol">Protocol; not <see cref="AnalyticsProtocolEnum.All"/>.</param>
        /// <returns>The handle.</returns>
        public AnalyticsContainerHandle GetContainer(ReadOnlySpan<char> containerId, AnalyticsProtocolEnum protocol)
        {
            if (containerId.IsEmpty) throw new ArgumentException("The container id is empty.", nameof(containerId));
            int p = ProtocolIndex(protocol);
            AnalyticsContainerHandle? handle;
            if (_ContainerLookups[p].TryGetValue(containerId, out handle)) return handle;
            return RegisterContainer(protocol, p, containerId.ToString());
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
        /// <param name="container">Container handle from <see cref="GetContainer(string, AnalyticsProtocolEnum)"/>.</param>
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
        /// The most connections of a protocol open at once since the sampler last drained the counters.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Peak.</returns>
        public long GetConnectionPeak(AnalyticsProtocolEnum protocol)
        {
            return Interlocked.Read(ref _ConnectionsPeak[ProtocolIndex(protocol)]);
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
                AnalyticsContainerRollup? row = null;
                for (int s = 0; s < handle.Stripes.Length; s++)
                {
                    AnalyticsContainerStripe? stripe = Volatile.Read(ref handle.Stripes[s]);
                    if (stripe is null) continue;
                    long[] totals = stripe.Totals;
                    long count = Interlocked.Exchange(ref totals[AnalyticsContainerStripe.CountCell], 0);
                    if (count == 0) continue;
                    if (row is null) row = target.GetOrAddContainer(handle.ContainerId, handle.Protocol);
                    row.RequestCount += count;
                    row.ErrorCount += Interlocked.Exchange(ref totals[AnalyticsContainerStripe.ErrorCell], 0);
                    row.ServerErrorCount += Interlocked.Exchange(ref totals[AnalyticsContainerStripe.ServerErrorCell], 0);
                    row.BytesIn += Interlocked.Exchange(ref totals[AnalyticsContainerStripe.BytesInCell], 0);
                    row.BytesOut += Interlocked.Exchange(ref totals[AnalyticsContainerStripe.BytesOutCell], 0);
                    int[] buckets = stripe.TotalBuckets;
                    for (int b = 0; b < buckets.Length; b++)
                    {
                        if (Volatile.Read(ref buckets[b]) == 0) continue;
                        row.Total.AddBucket(b, Interlocked.Exchange(ref buckets[b], 0));
                    }
                    row.Total.AddTotals(
                        Interlocked.Exchange(ref totals[AnalyticsContainerStripe.TotalSumCell], 0),
                        Interlocked.Exchange(ref totals[AnalyticsContainerStripe.TotalMaxCell], 0));
                }
            }

            int dimensionCount = Volatile.Read(ref _DimensionCellCount);
            AnalyticsDimensionCell[] cells = Volatile.Read(ref _DimensionCells);
            for (int d = 0; d < dimensionCount; d++)
            {
                AnalyticsDimensionCell cell = cells[d];
                long count = cell.Count.Drain();
                if (count == 0) continue;
                target.GetOrAddDimension(cell.Kind, cell.Protocol, cell.Value).Count += count;
            }

            foreach (KeyValuePair<string, SpaceSavingSketch> pair in _KeySketches)
            {
                if (pair.Value.TotalCount == 0) continue;
                SpaceSavingSketch fresh = new SpaceSavingSketch(SketchCapacity);
                if (!_KeySketches.TryUpdate(pair.Key, fresh, pair.Value)) continue;
                target.GetOrAddTopKeys(pair.Key, pair.Value.Capacity).Merge(pair.Value);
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

        private int SketchCapacity
        {
            get
            {
                return Math.Max(64, _TopKeysPerContainer * 4);
            }
        }

        private void ApplyCaptureSettings(AnalyticsSettings settings)
        {
            CaptureKeys = settings.CaptureKeys;
            CaptureClients = settings.CaptureClients;
            KeySampleRate = settings.KeySampleRate;
            TopKeysPerContainer = settings.TopKeysPerContainer;
            SlowRequestThresholdMs = settings.SlowRequestThresholdMs;
            SlowRequestMaxPerMinute = settings.SlowRequestMaxPerMinute;
        }

        private AnalyticsDimensionCell RegisterDimension(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, int p, string name)
        {
            lock (_RegistrationLock)
            {
                AnalyticsRollupKey key = new AnalyticsRollupKey(p, name, (int)kind);
                AnalyticsDimensionCell? existing;
                if (_DimensionsByKey.TryGetValue(key, out existing)) return existing;

                int slot = (int)kind * ProtocolSlots + p;
                if (_DimensionValueCounts[slot] >= GetDimensionCap(kind) && !String.Equals(name, OtherName, StringComparison.Ordinal))
                {
                    AnalyticsRollupKey otherKey = new AnalyticsRollupKey(p, OtherName, (int)kind);
                    if (_DimensionsByKey.TryGetValue(otherKey, out existing)) return existing;
                    AnalyticsDimensionCell other = AddDimensionCell(kind, protocol, OtherName);
                    _DimensionsByKey[otherKey] = other;
                    return other;
                }

                AnalyticsDimensionCell cell = AddDimensionCell(kind, protocol, name);
                _DimensionsByKey[key] = cell;
                _DimensionValueCounts[slot]++;
                return cell;
            }
        }

        private AnalyticsDimensionCell[] RegisterStatusCells(AnalyticsSeriesHandle series, int statusCode, long key)
        {
            // The protocol-level status code cell counts every code; the operation-level cell only codes of 400
            // and more, so excludeStatus can remove errors before aggregation at any grouping.
            string code = statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            AnalyticsDimensionCell protocolCell = GetDimension(AnalyticsDimensionKindEnum.StatusCode, series.Protocol, code);
            AnalyticsDimensionCell[] cells = statusCode >= 400
                ? new AnalyticsDimensionCell[] { protocolCell, GetDimension(AnalyticsDimensionKindEnum.OperationStatusCode, series.Protocol, code + " " + series.Operation) }
                : new AnalyticsDimensionCell[] { protocolCell };
            return _OperationStatusCells.GetOrAdd(key, cells);
        }

        private AnalyticsDimensionCell AddDimensionCell(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, string value)
        {
            AnalyticsDimensionCell cell = new AnalyticsDimensionCell(kind, protocol, value, Stripes);
            AnalyticsDimensionCell[] cells = _DimensionCells;
            if (_DimensionCellCount == cells.Length)
            {
                AnalyticsDimensionCell[] grown = new AnalyticsDimensionCell[cells.Length * 2];
                Array.Copy(cells, grown, cells.Length);
                Volatile.Write(ref _DimensionCells, grown);
                cells = grown;
            }
            cells[_DimensionCellCount] = cell;
            Volatile.Write(ref _DimensionCellCount, _DimensionCellCount + 1);
            Interlocked.Add(ref _EstimatedBytes, 64 + cell.Count.EstimatedBytes + StringBytes(value));
            return cell;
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
            AnalyticsContainerStripe?[] stripes = container.Stripes;
            int index = Thread.GetCurrentProcessorId() & (stripes.Length - 1);
            AnalyticsContainerStripe? stripe = Volatile.Read(ref stripes[index]);
            if (stripe is null) stripe = AllocateContainerStripe(stripes, index);

            if (endTicks < startTicks) endTicks = startTicks;
            long totalUs = TicksToMicroseconds(endTicks - startTicks);
            long[] totals = stripe.Totals;
            Interlocked.Increment(ref stripe.TotalBuckets[AnalyticsHistogram.GetBucketIndex(totalUs)]);
            if (statusClass != AnalyticsStatusClassEnum.Success) Interlocked.Increment(ref totals[AnalyticsContainerStripe.ErrorCell]);
            if (statusClass == AnalyticsStatusClassEnum.ServerError) Interlocked.Increment(ref totals[AnalyticsContainerStripe.ServerErrorCell]);
            if (bytesIn > 0) Interlocked.Add(ref totals[AnalyticsContainerStripe.BytesInCell], bytesIn);
            if (bytesOut > 0) Interlocked.Add(ref totals[AnalyticsContainerStripe.BytesOutCell], bytesOut);
            Interlocked.Add(ref totals[AnalyticsContainerStripe.TotalSumCell], totalUs);
            AnalyticsBucketHistogram.UpdateMax(ref totals[AnalyticsContainerStripe.TotalMaxCell], totalUs);
            Interlocked.Increment(ref totals[AnalyticsContainerStripe.CountCell]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private AnalyticsContainerStripe AllocateContainerStripe(AnalyticsContainerStripe?[] stripes, int index)
        {
            AnalyticsContainerStripe created = new AnalyticsContainerStripe();
            AnalyticsContainerStripe? existing = Interlocked.CompareExchange(ref stripes[index], created, null);
            if (existing is not null) return existing;
            Interlocked.Add(ref _EstimatedBytes, AnalyticsContainerStripe.EstimatedBytes);
            return created;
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
            AnalyticsContainerHandle handle = new AnalyticsContainerHandle(containerId, protocol, isOverflow, Stripes);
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
            Interlocked.Add(ref _EstimatedBytes, AnalyticsContainerHandle.BaseBytes(Stripes) + StringBytes(containerId));
            return handle;
        }

        #endregion
    }
}
