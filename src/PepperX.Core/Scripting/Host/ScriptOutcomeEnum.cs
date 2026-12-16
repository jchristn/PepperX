namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// How a script ended.
    /// </summary>
    internal enum ScriptOutcomeEnum
    {
        /// <summary>It returned a value. The value can be an error reply.</summary>
        Completed,

        /// <summary>It raised an error that nothing caught, or it was refused before it started.</summary>
        Error,

        /// <summary>It ran longer than its time limit.</summary>
        TimeLimit,

        /// <summary>It used more memory than its limit.</summary>
        MemoryLimit,

        /// <summary>It called more commands than its limit.</summary>
        CommandLimit,

        /// <summary>A user stopped it.</summary>
        Killed
    }
}
