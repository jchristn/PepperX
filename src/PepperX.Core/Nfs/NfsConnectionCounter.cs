namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using OpenNFS.Telemetry;

    /// <summary>
    /// Open NFS connections, counted from OpenNFS's own <c>opennfs.server.connections.active</c> metric, since the server has no
    /// property for it (FP14). It hears a connection open and close, nothing else, so it costs requests nothing. The metric
    /// belongs to the process: two controllers in one process count each other's connections.
    /// </summary>
    internal sealed class NfsConnectionCounter : IDisposable
    {
        #region Internal-Members

        internal long Count
        {
            get
            {
                return Math.Max(0, Interlocked.Read(ref _Count));
            }
        }

        #endregion

        #region Private-Members

        private readonly MeterListener _Listener = new MeterListener();
        private long _Count = 0;

        #endregion

        #region Constructors-and-Factories

        internal NfsConnectionCounter()
        {
            _Listener.InstrumentPublished = (instrument, listener) =>
            {
                if (String.Equals(instrument.Meter.Name, OpenNfsTelemetryNames.ServerMeterName, StringComparison.Ordinal)
                    && String.Equals(instrument.Name, OpenNfsTelemetryNames.ServerConnectionsActive, StringComparison.Ordinal))
                    listener.EnableMeasurementEvents(instrument);
            };
            _Listener.SetMeasurementEventCallback<long>(OnMeasurement);
            _Listener.SetMeasurementEventCallback<int>((instrument, value, tags, state) => OnMeasurement(instrument, value, tags, state));
            _Listener.Start();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop counting.
        /// </summary>
        public void Dispose()
        {
            _Listener.Dispose();
        }

        #endregion

        #region Private-Methods

        private void OnMeasurement(Instrument instrument, long value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            Interlocked.Add(ref _Count, value);
        }

        #endregion
    }
}
