namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.Analytics;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;

    /// <summary>
    /// The analytics side of one RESP connection (M25.3): arrival times of queued commands, the commands whose
    /// replies wait in the output buffer (recorded together when the buffer is flushed, so a pipeline's commands
    /// share their end time), and the cached container and client accumulators, so a command does no lookup.
    /// Used only by the connection's pump, except <see cref="Arrived"/>, which the listener calls.
    /// </summary>
    internal sealed class RespAnalyticsState
    {
        #region Internal-Members

        /// <summary>
        /// The resolved command of the command running now (set by <c>ExecuteAsync</c>).
        /// </summary>
        internal RespCommandSpec? Spec;

        /// <summary>
        /// Pending commands.
        /// </summary>
        internal int Count
        {
            get
            {
                return _Count;
            }
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentQueue<RespArrival> _Arrivals = new ConcurrentQueue<RespArrival>();
        private AnalyticsSeriesHandle[] _Series = new AnalyticsSeriesHandle[16];
        private AnalyticsStatusClassEnum[] _Classes = new AnalyticsStatusClassEnum[16];
        private long[] _Starts = new long[16];
        private long[] _Firsts = new long[16];
        private long[] _In = new long[16];
        private long[] _Out = new long[16];
        private byte[]?[] _Keys = new byte[]?[16];
        private int _Count = 0;
        private AnalyticsContainerHandle? _Container = null;
        private DataTypeContainer? _ContainerFor = null;
        private AnalyticsDimensionCell? _ClientCell = null;
        private string? _ClientFor = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Note a command's arrival (listener thread).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="ticks">Timestamp.</param>
        /// <param name="bytes">Bytes.</param>
        internal void Arrived(List<byte[]> args, long ticks, long bytes)
        {
            _Arrivals.Enqueue(new RespArrival(args, ticks, bytes));
        }

        /// <summary>
        /// The arrival of a command about to run, or the fallback when none was noted.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="fallbackTicks">Start used when no arrival matches.</param>
        /// <param name="bytes">Bytes of the command, or 0.</param>
        /// <returns>Start timestamp.</returns>
        internal long TakeArrival(List<byte[]> args, long fallbackTicks, out long bytes)
        {
            // TryDequeue only: ConcurrentQueue.TryPeek marks the segment preserved for observation, after which
            // its slots are never reused and every 32 to 1M arrivals allocate a new segment (about 46 B per
            // command, M25-17).
            RespArrival arrival;
            while (_Arrivals.TryDequeue(out arrival))
            {
                if (ReferenceEquals(arrival.Args, args))
                {
                    bytes = arrival.Bytes;
                    return arrival.Ticks;
                }
            }
            bytes = 0;
            return fallbackTicks;
        }

        /// <summary>
        /// Container accumulator of the connection's current container, cached until it changes.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        /// <param name="container">Resolved container, or null.</param>
        /// <returns>Accumulator, or null.</returns>
        internal AnalyticsContainerHandle? ContainerHandle(AnalyticsRecorder recorder, DataTypeContainer? container)
        {
            if (container == null) return null;
            if (!ReferenceEquals(container, _ContainerFor))
            {
                _Container = recorder.GetContainer(container.Id, AnalyticsProtocolEnum.Resp);
                _ContainerFor = container;
            }
            return _Container;
        }

        /// <summary>
        /// Client accumulator of the connection's library name, cached until it changes.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        /// <param name="libraryName">Library name (<c>CLIENT SETINFO lib-name</c>).</param>
        /// <returns>Accumulator.</returns>
        internal AnalyticsDimensionCell ClientCell(AnalyticsRecorder recorder, string libraryName)
        {
            if (_ClientCell == null || !ReferenceEquals(libraryName, _ClientFor))
            {
                _ClientCell = recorder.GetDimension(AnalyticsDimensionKindEnum.Client, AnalyticsProtocolEnum.Resp, String.IsNullOrEmpty(libraryName) ? "unknown" : libraryName);
                _ClientFor = libraryName;
            }
            return _ClientCell;
        }

        /// <summary>
        /// Hold a command whose reply is in the output buffer until the buffer is flushed.
        /// </summary>
        /// <param name="series">Series.</param>
        /// <param name="cls">Status class.</param>
        /// <param name="start">Start.</param>
        /// <param name="first">Reply ready.</param>
        /// <param name="bytesIn">Command bytes.</param>
        /// <param name="bytesOut">Reply bytes.</param>
        /// <param name="key">First key argument (kept for a slow request), or null.</param>
        internal void Add(AnalyticsSeriesHandle series, AnalyticsStatusClassEnum cls, long start, long first, long bytesIn, long bytesOut, byte[]? key)
        {
            if (_Count == _Series.Length) Grow();
            int i = _Count++;
            _Series[i] = series;
            _Classes[i] = cls;
            _Starts[i] = start;
            _Firsts[i] = first;
            _In[i] = bytesIn;
            _Out[i] = bytesOut;
            _Keys[i] = key;
        }

        /// <summary>
        /// Record every held command with the flush's end time.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        /// <param name="container">Container accumulator of the connection, or null.</param>
        /// <param name="containerId">Container id, or null.</param>
        /// <param name="endTicks">End.</param>
        /// <param name="nodeId">Node id for slow requests.</param>
        /// <param name="client">Client address for slow requests.</param>
        internal void Complete(AnalyticsRecorder recorder, AnalyticsContainerHandle? container, string? containerId, long endTicks, string nodeId, string client)
        {
            int count = _Count;
            if (count == 0) return;
            _Count = 0;
            for (int i = 0; i < count; i++)
            {
                AnalyticsSeriesHandle series = _Series[i];
                long start = _Starts[i];
                recorder.Record(series, _Classes[i], start, _Firsts[i], endTicks, _In[i], _Out[i]);
                if (container != null) recorder.RecordContainer(container, _Classes[i], start, endTicks, _In[i], _Out[i]);
                if (recorder.IsSlow(start, endTicks))
                {
                    recorder.AddSlowRequest(new AnalyticsSlowRequest
                    {
                        NodeId = nodeId,
                        CreatedUtc = DateTime.UtcNow,
                        Protocol = AnalyticsProtocolEnum.Resp,
                        Operation = series.Operation,
                        ContainerId = containerId,
                        ObjectKey = _Keys[i],
                        StatusClass = _Classes[i],
                        StatusCode = 0,
                        TtfbUs = AnalyticsRecorder.TicksToMicroseconds(_Firsts[i] - start),
                        TotalUs = AnalyticsRecorder.TicksToMicroseconds(endTicks - start),
                        BytesIn = _In[i],
                        BytesOut = _Out[i],
                        Client = client
                    });
                }
                _Keys[i] = null;
            }
        }

        /// <summary>
        /// The error kind of an error reply: its first word (<c>WRONGTYPE</c>, <c>OOM</c>, <c>ERR</c>).
        /// </summary>
        /// <param name="message">Error text.</param>
        /// <returns>Kind.</returns>
        internal static string ErrorKind(string? message)
        {
            if (String.IsNullOrEmpty(message)) return "ERR";
            int end = 0;
            while (end < message.Length && end < 32 && message[end] != ' ') end++;
            return end == 0 ? "ERR" : message.Substring(0, end);
        }

        #endregion

        #region Private-Methods

        private void Grow()
        {
            int size = _Series.Length * 2;
            Array.Resize(ref _Series, size);
            Array.Resize(ref _Classes, size);
            Array.Resize(ref _Starts, size);
            Array.Resize(ref _Firsts, size);
            Array.Resize(ref _In, size);
            Array.Resize(ref _Out, size);
            Array.Resize(ref _Keys, size);
        }

        #endregion
    }
}
