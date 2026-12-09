namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The number of records a bulk delete or prune removed.
    /// </summary>
    public class WardenDeleteCount
    {
        #region Public-Members

        /// <summary>
        /// Records deleted.
        /// </summary>
        public long DeletedCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenDeleteCount()
        {
        }

        #endregion
    }
}
