namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What one kind of call costs in round trips to PostgreSQL.
    /// </summary>
    public sealed class ScriptRoundTripRow
    {
        #region Public-Members

        /// <summary>The call, such as <c>FCALL compare-and-delete</c>.</summary>
        public string Operation { get; set; } = String.Empty;

        /// <summary>Calls made, one after the other on one connection.</summary>
        public int Calls { get; set; } = 0;

        /// <summary>Calls that failed.</summary>
        public int Errors { get; set; } = 0;

        /// <summary>The last error, or null.</summary>
        public string? LastError { get; set; } = null;

        /// <summary>Round trips per call, without those that the idle node makes in the same time.</summary>
        public double RoundTripsPerCall { get; set; } = 0;

        /// <summary>Statements per call, without those of the idle node. Several can share a round trip.</summary>
        public double StatementsPerCall { get; set; } = 0;

        /// <summary>Statements during the whole measurement that name the table of stored scripts.</summary>
        public long ScriptTableStatements { get; set; } = 0;

        /// <summary>Statements during the whole measurement that name the tables of function libraries.</summary>
        public long FunctionTableStatements { get; set; } = 0;

        /// <summary>Median latency of a call in milliseconds, through the counting proxy.</summary>
        public double P50Ms { get; set; } = 0;

        /// <summary>The most frequent statements, shortened, with executions per call.</summary>
        public Dictionary<string, double> Statements { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptRoundTripRow()
        {
        }

        #endregion
    }
}
