namespace PepperX.Warden.Server.Services
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using SyslogLogging;

    /// <summary>
    /// The state of one forwarded log record (<see cref="WardenOtlpLogBridge"/>): the body is the line itself, and the
    /// attributes carry the original severity, the <c>[Component]</c> the line starts with, and the entry's source,
    /// correlation ID, and properties. No <c>{OriginalFormat}</c> entry is emitted, so the exported body is the line
    /// verbatim. Immutable.
    /// </summary>
    public sealed class WardenLogState : IReadOnlyList<KeyValuePair<string, object?>>
    {
        /// <summary>
        /// Formats a state as its line.
        /// </summary>
        public static readonly Func<WardenLogState, Exception?, string> Format = (state, ex) => state._Message;

        /// <summary>
        /// Number of attributes.
        /// </summary>
        public int Count
        {
            get
            {
                return _Attributes.Count;
            }
        }

        /// <summary>
        /// The attribute at an index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>The attribute.</returns>
        public KeyValuePair<string, object?> this[int index]
        {
            get
            {
                return _Attributes[index];
            }
        }

        private readonly string _Message;
        private readonly List<KeyValuePair<string, object?>> _Attributes = new List<KeyValuePair<string, object?>>(4);

        /// <summary>
        /// Instantiate from a log entry.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
        public WardenLogState(LogEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            _Message = entry.Message ?? String.Empty;
            _Attributes.Add(new KeyValuePair<string, object?>(WardenOtlpLogBridge.SeverityAttribute, entry.Severity.ToString()));
            string? component = Component(_Message);
            if (component != null) _Attributes.Add(new KeyValuePair<string, object?>(WardenOtlpLogBridge.ComponentAttribute, component));
            if (!String.IsNullOrEmpty(entry.Source)) _Attributes.Add(new KeyValuePair<string, object?>("warden.log.source", entry.Source));
            if (!String.IsNullOrEmpty(entry.CorrelationId)) _Attributes.Add(new KeyValuePair<string, object?>("warden.log.correlation_id", entry.CorrelationId));
            if (entry.Properties != null)
            {
                foreach (KeyValuePair<string, object> property in entry.Properties)
                {
                    if (!String.IsNullOrEmpty(property.Key)) _Attributes.Add(new KeyValuePair<string, object?>(property.Key, property.Value));
                }
            }
        }

        /// <inheritdoc />
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            return _Attributes.GetEnumerator();
        }

        /// <inheritdoc />
        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        /// <summary>
        /// The line.
        /// </summary>
        /// <returns>The line.</returns>
        public override string ToString()
        {
            return _Message;
        }

        private static string? Component(string message)
        {
            if (message.Length < 3 || message[0] != '[') return null;
            int close = message.IndexOf(']', 1);
            if (close <= 1 || close > 64) return null;
            return message.Substring(1, close - 1);
        }
    }
}
