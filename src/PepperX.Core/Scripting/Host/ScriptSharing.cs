namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// What the analysis of a script found about running it beside other operations of its database.
    /// </summary>
    internal sealed class ScriptSharing
    {
        #region Internal-Members

        /// <summary>Why it has to run alone, or null.</summary>
        internal string? ExclusiveReason { get; init; } = null;

        /// <summary>Whether its time grows with what its keys hold, beyond that of one command.</summary>
        internal bool ReadsWholeValues { get; init; } = false;

        /// <summary>Whether it has a loop over <c>ARGV</c>.</summary>
        internal bool LoopsOverArguments { get; init; } = false;

        #endregion
    }
}
