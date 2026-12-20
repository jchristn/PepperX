namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core.Telemetry;

    /// <summary>
    /// Records every measurement and span of the PepperX meter and activity source while alive, with instrument
    /// unit and tags, for the T-TEL cases. Observable instruments are read on demand with <see cref="Collect"/>.
    /// </summary>
    public sealed class TelemetryCapture : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Spans stopped while alive.
        /// </summary>
        public IReadOnlyList<Activity> Spans
        {
            get
            {
                return _Spans.ToArray();
            }
        }

        #endregion

        #region Private-Members

        private readonly MeterListener _Listener = new MeterListener();
        private readonly ActivityListener _Activities;
        private readonly ConcurrentQueue<TelemetryMeasurement> _Measurements = new ConcurrentQueue<TelemetryMeasurement>();
        private readonly ConcurrentQueue<Activity> _Spans = new ConcurrentQueue<Activity>();
        private readonly ConcurrentDictionary<string, Instrument> _Instruments = new ConcurrentDictionary<string, Instrument>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start listening to the PepperX meter and activity source.
        /// </summary>
        public TelemetryCapture()
        {
            _Listener.InstrumentPublished = (instrument, listener) =>
            {
                if (!IsOurs(instrument.Meter.Name)) return;
                _Instruments[instrument.Name] = instrument;
                listener.EnableMeasurementEvents(instrument);
            };
            _Listener.SetMeasurementEventCallback<long>((i, v, t, _) => Add(i, v, t));
            _Listener.SetMeasurementEventCallback<int>((i, v, t, _) => Add(i, v, t));
            _Listener.SetMeasurementEventCallback<double>((i, v, t, _) => Add(i, v, t));
            _Listener.Start();

            _Activities = new ActivityListener
            {
                ShouldListenTo = source => IsOurs(source.Name),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => _Spans.Enqueue(activity)
            };
            ActivitySource.AddActivityListener(_Activities);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read every observable instrument once.
        /// </summary>
        public void Collect()
        {
            _Listener.RecordObservableInstruments();
        }

        /// <summary>
        /// The published instrument with this name, or null.
        /// </summary>
        /// <param name="name">Instrument name.</param>
        /// <returns>Instrument or null.</returns>
        public Instrument? Instrument(string name)
        {
            Instrument? found;
            return _Instruments.TryGetValue(name, out found) ? found : null;
        }

        /// <summary>
        /// Measurements recorded for an instrument.
        /// </summary>
        /// <param name="name">Instrument name.</param>
        /// <returns>Measurements, oldest first.</returns>
        public List<TelemetryMeasurement> Of(string name)
        {
            return _Measurements.Where(m => m.Name == name).ToList();
        }

        /// <summary>
        /// Sum of measurements for an instrument whose tags include every given tag.
        /// </summary>
        /// <param name="name">Instrument name.</param>
        /// <param name="tags">Tags to match (key, value as text).</param>
        /// <returns>Sum.</returns>
        public double Sum(string name, params string[] tags)
        {
            return Of(name).Where(m => m.Matches(tags)).Sum(m => m.Value);
        }

        /// <summary>
        /// Latest measurement of an observable instrument after a fresh <see cref="Collect"/>, matching tags.
        /// </summary>
        /// <param name="name">Instrument name.</param>
        /// <param name="tags">Tags to match.</param>
        /// <returns>Latest value, or null when none.</returns>
        public double? Observe(string name, params string[] tags)
        {
            int before = _Measurements.Count;
            Collect();
            List<TelemetryMeasurement> fresh = _Measurements.Skip(before).Where(m => m.Name == name && m.Matches(tags)).ToList();
            if (fresh.Count == 0) return null;
            return fresh.Sum(m => m.Value);
        }

        /// <summary>
        /// Wait until a span with this name has stopped.
        /// </summary>
        /// <param name="name">Span name.</param>
        /// <param name="timeout">Timeout.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The span, or null on timeout.</returns>
        public async Task<Activity?> WaitForSpanAsync(string name, TimeSpan timeout, CancellationToken ct)
        {
            Activity? found = null;
            await TestWait.UntilAsync(() =>
            {
                found = _Spans.FirstOrDefault(s => s.OperationName == name);
                return found != null;
            }, ct, timeout).ConfigureAwait(false);
            return found;
        }

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Dispose()
        {
            _Listener.Dispose();
            _Activities.Dispose();
        }

        #endregion

        #region Private-Methods

        private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            Dictionary<string, string> copy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> tag in tags) copy[tag.Key] = tag.Value?.ToString() ?? String.Empty;
            _Measurements.Enqueue(new TelemetryMeasurement(instrument.Name, instrument.Unit, value, copy));
        }

        #endregion

        private static bool IsOurs(string name)
        {
            return name == PepperXTelemetry.SourceName || name == StorageNodeTelemetry.SourceName;
        }
    }
}
