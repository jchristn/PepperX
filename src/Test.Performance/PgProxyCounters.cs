namespace Test.Performance
{
    using System;
    using System.Collections.Concurrent;
    using System.Text;
    using System.Threading;

    /// <summary>
    /// Counters of the PostgreSQL proxy, shared by its connections. Thread-safe.
    /// </summary>
    public sealed class PgProxyCounters
    {
        #region Private-Members

        private const int _MaxText = 300;
        private const int _MaxTexts = 2000;
        private long _RoundTrips = 0;
        private long _Statements = 0;
        private readonly ConcurrentDictionary<string, long> _ByText = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PgProxyCounters()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count a round trip.
        /// </summary>
        public void RoundTrip()
        {
            Interlocked.Increment(ref _RoundTrips);
        }

        /// <summary>
        /// Count an executed statement.
        /// </summary>
        /// <param name="text">Text of the statement.</param>
        public void Statement(string text)
        {
            Interlocked.Increment(ref _Statements);
            string key = Shorten(text ?? String.Empty);
            if (_ByText.Count >= _MaxTexts && !_ByText.ContainsKey(key)) key = "(other)";
            _ByText.AddOrUpdate(key, 1, (k, v) => v + 1);
        }

        /// <summary>
        /// The counts so far.
        /// </summary>
        /// <returns>A copy.</returns>
        public PgProxySnapshot Snapshot()
        {
            PgProxySnapshot snapshot = new PgProxySnapshot { RoundTrips = Interlocked.Read(ref _RoundTrips), Statements = Interlocked.Read(ref _Statements) };
            foreach (string key in _ByText.Keys) if (_ByText.TryGetValue(key, out long count)) snapshot.ByText[key] = count;
            return snapshot;
        }

        #endregion

        #region Private-Methods

        private static string Shorten(string text)
        {
            StringBuilder sb = new StringBuilder();
            bool space = false;
            foreach (char c in text)
            {
                if (Char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(c);
                if (sb.Length >= _MaxText) break;
            }
            return sb.ToString();
        }

        #endregion
    }
}
