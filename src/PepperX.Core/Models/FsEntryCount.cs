namespace PepperX.Core.Models
{
    /// <summary>
    /// How many names a folder has (archive/FILE_PROTOCOLS_PLAN.md FP6.7).
    /// </summary>
    public class FsEntryCount
    {
        #region Public-Members

        /// <summary>
        /// Names in the folder, or those with the prefix asked for.
        /// </summary>
        public long Total { get; set; } = 0;

        /// <summary>
        /// Those after the name asked for, in byte order; the total when no name was given.
        /// </summary>
        public long After { get; set; } = 0;

        #endregion
    }
}
