namespace PepperX.Warden.Server.Services
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using Microsoft.Extensions.Logging;
    using SyslogLogging;

    /// <summary>
    /// Forwards every line Warden writes through SyslogLogging's <see cref="LoggingModule"/> into an OpenTelemetry
    /// <see cref="ILogger"/> (Radiant's logs pipeline), so <c>Telemetry.EnableLogs</c> exports Warden's log output over
    /// OTLP. Radiant exports only records written to its own <see cref="ILoggerFactory"/>, and Warden logs only through
    /// <see cref="LoggingModule"/>, the same arrangement as PepperX's own <c>OtlpLogBridge</c>. The bridge subscribes to
    /// <see cref="LoggingModule.MessageLogged"/>, which fires on the writing thread for entries at or above the module's
    /// minimum severity, so <c>Logging.MinimumSeverity</c> governs what is exported. A record carries the trace and span
    /// of the request that wrote it. Thread-safe.
    /// </summary>
    public sealed class WardenOtlpLogBridge : IDisposable
    {
        /// <summary>
        /// Attribute carrying the original SyslogLogging severity name (Alert, Critical, and Emergency all map to the
        /// one OTLP FATAL level, so the name is kept for filtering).
        /// </summary>
        public const string SeverityAttribute = "warden.log.severity";

        /// <summary>
        /// Attribute carrying the component parsed from a <c>[Component] message</c> line.
        /// </summary>
        public const string ComponentAttribute = "warden.log.component";

        [ThreadStatic]
        private static bool _Suppressed;

        private readonly LoggingModule _Logging;
        private readonly ILogger _Logger;
        private int _Disposed = 0;

        /// <summary>
        /// Start forwarding <paramref name="logging"/>'s entries to <paramref name="logger"/>.
        /// </summary>
        /// <param name="logging">Logging module to observe.</param>
        /// <param name="logger">Destination logger, normally from Radiant's logs pipeline.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public WardenOtlpLogBridge(LoggingModule logging, ILogger logger)
        {
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _Logging.MessageLogged += OnMessageLogged;
        }

        /// <summary>
        /// Run <paramref name="action"/> with forwarding suppressed on the current thread. Used for the telemetry
        /// pipeline's own diagnostics, so an exporter failure cannot feed records back into the exporter.
        /// </summary>
        /// <param name="action">Action to run.</param>
        /// <exception cref="ArgumentNullException"><paramref name="action"/> is null.</exception>
        public static void Suppressed(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            bool previous = _Suppressed;
            _Suppressed = true;
            try
            {
                action();
            }
            finally
            {
                _Suppressed = previous;
            }
        }

        /// <summary>
        /// Map a SyslogLogging severity to a <see cref="LogLevel"/> (OTLP severity Debug 5, Information 9, Warning 13,
        /// Error 17, Critical 21).
        /// </summary>
        /// <param name="severity">SyslogLogging severity.</param>
        /// <returns>The log level.</returns>
        public static LogLevel MapSeverity(Severity severity)
        {
            switch (severity)
            {
                case Severity.Debug:
                    return LogLevel.Debug;
                case Severity.Info:
                    return LogLevel.Information;
                case Severity.Warn:
                    return LogLevel.Warning;
                case Severity.Error:
                    return LogLevel.Error;
                default:
                    return LogLevel.Critical;
            }
        }

        /// <summary>
        /// Stop forwarding.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Logging.MessageLogged -= OnMessageLogged;
        }

        private void OnMessageLogged(LogEntry entry)
        {
            if (_Suppressed || entry == null || Volatile.Read(ref _Disposed) != 0) return;
            LogLevel level = MapSeverity(entry.Severity);
            if (!_Logger.IsEnabled(level)) return;

            Activity? current = Activity.Current;
            Activity? originating = Originating(current, entry.SpanId);
            bool swap = !ReferenceEquals(current, originating);
            if (swap) Activity.Current = originating;
            try
            {
                _Logger.Log(level, default(EventId), new WardenLogState(entry), entry.Exception, WardenLogState.Format);
            }
            finally
            {
                if (swap) Activity.Current = current;
            }
        }

        private static Activity? Originating(Activity? current, string? spanId)
        {
            if (String.IsNullOrEmpty(spanId)) return null;
            for (Activity? a = current; a != null; a = a.Parent)
            {
                if (String.Equals(a.SpanId.ToHexString(), spanId, StringComparison.Ordinal)) return a;
            }

            return current;
        }
    }
}
