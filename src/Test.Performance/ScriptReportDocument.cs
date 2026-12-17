namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The machine-readable result of a pass of the script benchmark.
    /// </summary>
    public sealed class ScriptReportDocument
    {
        #region Public-Members

        /// <summary>Version of this format.</summary>
        public int FormatVersion { get; set; } = 1;

        /// <summary>When the report was written, ISO 8601, UTC.</summary>
        public string CreatedUtc { get; set; } = String.Empty;

        /// <summary>Whether the pass ran to its end on a quiet machine. When false, its numbers must not be published.</summary>
        public bool IsValid { get; set; } = false;

        /// <summary>Why the pass is not valid.</summary>
        public List<string> Problems { get; set; } = new List<string>();

        /// <summary>Machine, commits, images, and options, as the script wrote them.</summary>
        public SortedDictionary<string, string> Facts { get; set; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The targets of the plan.</summary>
        public List<ScriptTargetResult> Targets { get; set; } = new List<ScriptTargetResult>();

        /// <summary>Every comparison.</summary>
        public List<PairedComparison> Comparisons { get; set; } = new List<PairedComparison>();

        /// <summary>The raw rounds.</summary>
        public List<ScriptBenchRound> Rounds { get; set; } = new List<ScriptBenchRound>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptReportDocument()
        {
        }

        #endregion
    }
}
