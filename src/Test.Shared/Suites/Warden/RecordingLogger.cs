namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using Microsoft.Extensions.Logging;

    /// <summary>
    /// An <see cref="ILogger"/> that keeps every record it receives, with its level, formatted message, and state
    /// attributes, for checking what the OTLP log bridge forwards. Thread-safe.
    /// </summary>
    public sealed class RecordingLogger : ILogger
    {
        /// <summary>
        /// Lowest level the logger accepts. Default <see cref="LogLevel.Trace"/>.
        /// </summary>
        public LogLevel MinimumLevel { get; set; } = LogLevel.Trace;

        /// <summary>
        /// A copy of the records received so far: level, message, and attributes.
        /// </summary>
        public List<KeyValuePair<LogLevel, KeyValuePair<string, Dictionary<string, object?>>>> Records
        {
            get
            {
                lock (_Lock)
                {
                    return new List<KeyValuePair<LogLevel, KeyValuePair<string, Dictionary<string, object?>>>>(_Records);
                }
            }
        }

        private readonly object _Lock = new object();
        private readonly List<KeyValuePair<LogLevel, KeyValuePair<string, Dictionary<string, object?>>>> _Records = new List<KeyValuePair<LogLevel, KeyValuePair<string, Dictionary<string, object?>>>>();

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= MinimumLevel;
        }

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Dictionary<string, object?> attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
            IEnumerable<KeyValuePair<string, object?>>? pairs = state as IEnumerable<KeyValuePair<string, object?>>;
            if (pairs != null)
            {
                foreach (KeyValuePair<string, object?> pair in pairs) attributes[pair.Key] = pair.Value;
            }

            string message = formatter(state, exception);
            lock (_Lock)
            {
                _Records.Add(new KeyValuePair<LogLevel, KeyValuePair<string, Dictionary<string, object?>>>(logLevel, new KeyValuePair<string, Dictionary<string, object?>>(message, attributes)));
            }
        }
    }
}
