namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// What <c>SCRIPT KILL</c> did. A larger value decides the reply when several scripts or nodes answer.
    /// </summary>
    internal enum ScriptKillResultEnum
    {
        /// <summary>No script runs that the caller may stop.</summary>
        None = 0,

        /// <summary>The script has written, and its writes cannot be undone.</summary>
        Unkillable = 1,

        /// <summary>The script is stopped.</summary>
        Killed = 2
    }
}
