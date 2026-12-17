namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The run of one script of a transaction, for the statistics.
    /// </summary>
    internal sealed class ScriptRunRecord
    {
        #region Internal-Members

        /// <summary>Outcome, as in <see cref="ScriptTelemetry"/>.</summary>
        internal string Outcome { get; }

        /// <summary>How long it took.</summary>
        internal TimeSpan Elapsed { get; }

        /// <summary>Commands that it called.</summary>
        internal int Commands { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="elapsed">How long it took.</param>
        /// <param name="commands">Commands.</param>
        internal ScriptRunRecord(string outcome, TimeSpan elapsed, int commands)
        {
            Outcome = outcome;
            Elapsed = elapsed;
            Commands = commands;
        }

        #endregion
    }
}
