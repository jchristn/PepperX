namespace PepperX.Core.Enums
{
    /// <summary>
    /// What happened when an extent no longer live was reclaimed (D37).
    /// </summary>
    public enum ExtentReclaimOutcomeEnum
    {
        /// <summary>
        /// Nothing references the extent: its file and row were destroyed.
        /// </summary>
        Destroyed,

        /// <summary>
        /// A backup or a restored object references the extent: it is now retained and its file kept.
        /// </summary>
        Retained,

        /// <summary>
        /// The row was already gone (another node reclaimed it), or it is live again; nothing was done.
        /// </summary>
        Skipped
    }
}
