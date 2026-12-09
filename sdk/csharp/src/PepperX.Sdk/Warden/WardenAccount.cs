namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// An account: the top of the Warden hierarchy, owning tenants and administrators.
    /// </summary>
    public class WardenAccount
    {
        #region Public-Members

        /// <summary>
        /// Record ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Whether the record is protected (cannot be changed or deleted).
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenAccount()
        {
        }

        #endregion
    }
}
