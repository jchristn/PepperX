namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What the counting proxy in front of PostgreSQL has seen since it started.
    /// </summary>
    public sealed class PgProxySnapshot
    {
        #region Public-Members

        /// <summary>Round trips: times that a client sent something after the server had answered.</summary>
        public long RoundTrips { get; set; } = 0;

        /// <summary>Statements executed.</summary>
        public long Statements { get; set; } = 0;

        /// <summary>Executions by statement text, with white space collapsed and the end cut off.</summary>
        public Dictionary<string, long> ByText { get; set; } = new Dictionary<string, long>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PgProxySnapshot()
        {
        }

        #endregion
    }
}
