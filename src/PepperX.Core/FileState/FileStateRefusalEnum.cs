namespace PepperX.Core.FileState
{
    /// <summary>
    /// Why a guarded change was not applied.
    /// </summary>
    public enum FileStateRefusalEnum
    {
        /// <summary>
        /// The token is not the instance's current one, or the instance's lease ended.
        /// </summary>
        Fenced,

        /// <summary>
        /// A later change of the same item was applied already.
        /// </summary>
        Stale,

        /// <summary>
        /// The grace period is not the one the server believes in.
        /// </summary>
        Grace
    }
}
