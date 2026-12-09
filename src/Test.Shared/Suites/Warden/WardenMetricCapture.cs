namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Text;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Listens to the <c>PepperX.Warden</c> meter for the life of a test and sums long measurements by instrument
    /// name and tag set. Measurements from other threads (another test) are included, so assertions use tag values
    /// unique to the test or check for at least the expected count.
    /// </summary>
    public sealed class WardenMetricCapture : IDisposable
    {
        /// <summary>
        /// Instrument names published by the meter while listening.
        /// </summary>
        public ConcurrentDictionary<string, bool> Instruments { get; } = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        private readonly MeterListener _Listener = new MeterListener();
        private readonly ConcurrentDictionary<string, long> _Sums = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Start listening.
        /// </summary>
        public WardenMetricCapture()
        {
            _Listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name != WardenTelemetry.SourceName) return;
                Instruments[instrument.Name] = true;
                listener.EnableMeasurementEvents(instrument);
            };
            _Listener.SetMeasurementEventCallback<long>(OnLong);
            _Listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => OnLong(instrument, 1, tags, state));
            _Listener.Start();
        }

        /// <summary>
        /// Sum of an instrument's measurements whose tags include every given pair (as <c>key=value</c>).
        /// </summary>
        /// <param name="instrument">Instrument name.</param>
        /// <param name="tags">Required tags as <c>key=value</c>.</param>
        /// <returns>The sum.</returns>
        public long Sum(string instrument, params string[] tags)
        {
            long total = 0;
            foreach (KeyValuePair<string, long> pair in _Sums)
            {
                if (!pair.Key.StartsWith(instrument + "|", StringComparison.Ordinal)) continue;
                bool all = true;
                foreach (string tag in tags)
                {
                    if (!pair.Key.Contains("|" + tag + "|", StringComparison.Ordinal)) all = false;
                }

                if (all) total += pair.Value;
            }

            return total;
        }

        /// <summary>
        /// Observe observable instruments now.
        /// </summary>
        public void Observe()
        {
            _Listener.RecordObservableInstruments();
        }

        /// <summary>
        /// Stop listening.
        /// </summary>
        public void Dispose()
        {
            _Listener.Dispose();
        }

        private void OnLong(Instrument instrument, long value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            StringBuilder key = new StringBuilder(instrument.Name).Append('|');
            foreach (KeyValuePair<string, object?> tag in tags) key.Append(tag.Key).Append('=').Append(tag.Value).Append('|');
            _Sums.AddOrUpdate(key.ToString(), value, (k, existing) => existing + value);
        }
    }
}
