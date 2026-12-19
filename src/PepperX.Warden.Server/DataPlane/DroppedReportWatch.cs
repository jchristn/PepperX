namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Warns when Switchboard drops reports of finished requests (its counter <c>switchboard_completion_dropped_total</c>):
    /// the tenant slot of such a request stays taken until <see cref="TenantSlots.EndLost"/> can free it. The reports dropped
    /// within a short time are one warning. The counter is one for the process. Thread-safe.
    /// </summary>
    internal sealed class DroppedReportWatch : IDisposable
    {
        /// <summary>
        /// The instrument of Switchboard that counts dropped reports.
        /// </summary>
        internal const string InstrumentName = "switchboard_completion_dropped_total";

        /// <summary>
        /// Reports dropped since the watch began.
        /// </summary>
        internal long Total
        {
            get
            {
                return Interlocked.Read(ref _Total);
            }
        }

        private const string _Header = "[DroppedReportWatch] ";
        private readonly Action<string> _Warn;
        private readonly TimeSpan _Collect;
        private readonly MeterListener _Listener = new MeterListener();
        private readonly Timer _Timer;
        private long _Dropped = 0;
        private long _Total = 0;

        /// <summary>
        /// Instantiate and start to watch.
        /// </summary>
        /// <param name="warn">Logs a warning.</param>
        /// <param name="collect">How long dropped reports are collected for one warning.</param>
        /// <exception cref="ArgumentNullException"><paramref name="warn"/> is null.</exception>
        internal DroppedReportWatch(Action<string> warn, TimeSpan collect)
        {
            _Warn = warn ?? throw new ArgumentNullException(nameof(warn));
            _Collect = collect;
            _Timer = new Timer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _Listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == InstrumentName && instrument.Meter.Name == SwitchboardTelemetry.Meter.Name) listener.EnableMeasurementEvents(instrument);
            };
            _Listener.SetMeasurementEventCallback<long>(OnDropped);
            _Listener.Start();
        }

        /// <summary>
        /// Stop, with a warning for what was collected last.
        /// </summary>
        public void Dispose()
        {
            _Listener.Dispose();
            _Timer.Dispose();
            OnTimer(null);
        }

        private void OnDropped(Instrument instrument, long value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "kind" && !String.Equals(tag.Value as string, "request", StringComparison.Ordinal)) return;
            }

            Interlocked.Add(ref _Total, value);
            if (Interlocked.Add(ref _Dropped, value) != value) return;
            try
            {
                _Timer.Change(_Collect, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Stopping.
            }
        }

        private void OnTimer(object? state)
        {
            long dropped = Interlocked.Exchange(ref _Dropped, 0);
            if (dropped == 0) return;
            _Warn(_Header + "Switchboard dropped the reports of " + dropped + " finished requests; the tenant slots they held stay taken until their listener serves no other request, those of GET / and HEAD / until Warden restarts");
        }
    }
}
