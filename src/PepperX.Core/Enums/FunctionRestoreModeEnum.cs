namespace PepperX.Core.Enums
{
    /// <summary>
    /// What restoring a full backup does with function libraries.
    /// </summary>
    public enum FunctionRestoreModeEnum
    {
        /// <summary>
        /// Add those of the backup. A different library or function of the same name is an error, and nothing is restored.
        /// </summary>
        Append = 0,

        /// <summary>
        /// Add those of the backup, and replace libraries of the same name.
        /// </summary>
        Replace = 1,

        /// <summary>
        /// Delete the existing ones first.
        /// </summary>
        Flush = 2,

        /// <summary>
        /// Leave the libraries alone.
        /// </summary>
        Skip = 3
    }
}
