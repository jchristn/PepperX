namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What one reap of deferred deletes did in the metadata database
    /// (<see cref="Database.Interfaces.IDeferredDeleteMethods.ReapAsync"/>): the rows now tombstoned, which the caller must
    /// finish, and the handles removed because their controller lost its lease. Not thread-safe.
    /// </summary>
    public sealed class DeferredDeleteReap
    {
        #region Public-Members

        /// <summary>
        /// Rows of freed objects, now <c>Deleting</c>.
        /// </summary>
        public List<Extent> Tombstoned { get; set; } = new List<Extent>();

        /// <summary>
        /// Handles removed because the controller that held them lost its lease.
        /// </summary>
        public int HandlesExpired { get; set; } = 0;

        #endregion
    }
}
