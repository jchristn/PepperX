namespace PepperX.Core.Models
{
    /// <summary>
    /// The NFS grace period, in which only clients that held state before a failure may take it again.
    /// </summary>
    public class FileStateGrace
    {
        #region Public-Members

        /// <summary>
        /// Number of the grace period.
        /// </summary>
        public long Generation { get; set; } = 0;

        /// <summary>
        /// Milliseconds since it started.
        /// </summary>
        public int ElapsedMs { get; set; } = 0;

        /// <summary>
        /// Milliseconds until it ends.
        /// </summary>
        public int RemainingMs { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileStateGrace()
        {
        }

        #endregion
    }
}
