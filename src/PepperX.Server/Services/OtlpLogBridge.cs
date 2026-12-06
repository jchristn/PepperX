namespace PepperX.Server.Services
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Diagnostics;
    using Microsoft.Extensions.Logging;
    using SyslogLogging;

    /// <summary>
    /// Forwards every line PepperX writes through SyslogLogging's <see cref="LoggingModule"/> into an
    /// OpenTelemetry-backed <see cref="ILogger"/>, so the lines are exported over OTLP.
    /// <para>
    /// Radiant's logs pipeline only exports records written to its own <see cref="ILoggerFactory"/>. PepperX
    /// logs exclusively through <see cref="LoggingModule"/>, so without this bridge the logs pillar exports
    /// nothing. The bridge subscribes to <see cref="LoggingModule.MessageLogged"/>, which fires synchronously on
    /// the writing thread only for entries at or above the module's minimum severity, so the configured log
    /// level governs what is exported.
    /// </para>
    /// <para>
    /// Trace correlation: OpenTelemetry stamps a log record with <see cref="Activity.Current"/>. The entry already
    /// carries the trace/span ids that were current when it was created; if SyslogLogging's own instrumentation
    /// has pushed a child activity in between, the bridge restores the originating activity for the duration of
    /// the forward so the exported record links to the request span, not to the logging library's span.
    /// </para>
    /// </summary>
    internal sealed class OtlpLogBridge : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Attribute carrying PepperX's original severity name (Alert, Critical, and Emergency all map to the
        /// single OTLP FATAL level, so the name is kept for filtering).
        /// </summary>
        public const string SeverityAttribute = "pepperx.log.severity";

        /// <summary>
        /// Attribute carrying the component parsed from a "[Component] message" header.
        /// </summary>
        public const string ComponentAttribute = "pepperx.log.component";

        #endregion

        #region Private-Members

        [ThreadStatic]
        private static bool _Suppressed;

        private readonly LoggingModule _Logging;
        private readonly ILogger _Logger;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start forwarding <paramref name="logging"/>'s entries to <paramref name="logger"/>.
        /// </summary>
        /// <param name="logging">Logging module to observe.</param>
        /// <param name="logger">Destination logger, typically from Radiant's logs pipeline.</param>
        public OtlpLogBridge(LoggingModule logging, ILogger logger)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _Logging.MessageLogged += OnMessageLogged;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run <paramref name="action"/> with forwarding suppressed on the current thread. Used for the telemetry
        /// pipeline's own diagnostics so an exporter failure cannot feed log records back into the exporter.
        /// </summary>
        /// <param name="action">Action to run.</param>
        public static void Suppressed(Action action)
        {
            bool previous = _Suppressed;
            _Suppressed = true;
            try { action(); }
            finally { _Suppressed = previous; }
        }

        /// <summary>
        /// Map a SyslogLogging severity to a <see cref="LogLevel"/> (and from there to an OTLP severity number:
        /// Debug 5, Information 9, Warning 13, Error 17, Critical 21).
        /// </summary>
        /// <param name="severity">SyslogLogging severity.</param>
        /// <returns>Log level.</returns>
        public static LogLevel MapSeverity(Severity severity)
        {
            switch (severity)
            {
                case Severity.Debug: return LogLevel.Debug;
                case Severity.Info: return LogLevel.Information;
                case Severity.Warn: return LogLevel.Warning;
                case Severity.Error: return LogLevel.Error;
                default: return LogLevel.Critical; // Alert, Critical, Emergency
            }
        }

        /// <summary>
        /// Stop forwarding.
        /// </summary>
        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Logging.MessageLogged -= OnMessageLogged;
        }

        #endregion

        #region Private-Methods

        private void OnMessageLogged(LogEntry entry)
        {
            if (_Suppressed || entry == null || System.Threading.Volatile.Read(ref _Disposed) != 0) return;

            LogLevel level = MapSeverity(entry.Severity);
            if (!_Logger.IsEnabled(level)) return;

            Activity? current = Activity.Current;
            Activity? originating = FindOriginating(current, entry.SpanId);
            bool swap = !ReferenceEquals(current, originating);
            if (swap) Activity.Current = originating;

            try
            {
                _Logger.Log(level, default(EventId), new EntryState(entry), entry.Exception, EntryState.Format);
            }
            finally
            {
                if (swap) Activity.Current = current;
            }
        }

        private static Activity? FindOriginating(Activity? current, string? spanId)
        {
            if (String.IsNullOrEmpty(spanId)) return null;
            for (Activity? a = current; a != null; a = a.Parent)
            {
                if (String.Equals(a.SpanId.ToHexString(), spanId, StringComparison.Ordinal)) return a;
            }
            // The entry's span is not on this thread's chain (should not happen for synchronous delivery);
            // leave the context as it is rather than drop correlation.
            return current;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Log state: the formatted message is the line itself; attributes carry PepperX-specific context.
        /// No "{OriginalFormat}" entry is emitted, so the exported body is the line verbatim.
        /// </summary>
        private sealed class EntryState : IReadOnlyList<KeyValuePair<string, object?>>
        {
            public static readonly Func<EntryState, Exception?, string> Format = (state, _) => state._Message;

            private readonly string _Message;
            private readonly List<KeyValuePair<string, object?>> _Attributes = new List<KeyValuePair<string, object?>>(4);

            public EntryState(LogEntry entry)
            {
                _Message = entry.Message ?? String.Empty;
                _Attributes.Add(new KeyValuePair<string, object?>(SeverityAttribute, entry.Severity.ToString()));

                string? component = ParseComponent(_Message);
                if (component != null) _Attributes.Add(new KeyValuePair<string, object?>(ComponentAttribute, component));
                if (!String.IsNullOrEmpty(entry.Source)) _Attributes.Add(new KeyValuePair<string, object?>("pepperx.log.source", entry.Source));
                if (!String.IsNullOrEmpty(entry.CorrelationId)) _Attributes.Add(new KeyValuePair<string, object?>("pepperx.log.correlation_id", entry.CorrelationId));

                if (entry.Properties != null)
                {
                    foreach (KeyValuePair<string, object> p in entry.Properties)
                    {
                        if (!String.IsNullOrEmpty(p.Key)) _Attributes.Add(new KeyValuePair<string, object?>(p.Key, p.Value));
                    }
                }
            }

            public int Count => _Attributes.Count;

            public KeyValuePair<string, object?> this[int index] => _Attributes[index];

            public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _Attributes.GetEnumerator();

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            public override string ToString() => _Message;

            private static string? ParseComponent(string message)
            {
                // PepperX lines are written as "[Component] text".
                if (message.Length < 3 || message[0] != '[') return null;
                int close = message.IndexOf(']', 1);
                if (close <= 1 || close > 64) return null;
                return message.Substring(1, close - 1);
            }
        }

        #endregion
    }
}
