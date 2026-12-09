namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// An account-level administrator (a system administrator that is not a tenant user).
    /// </summary>
    public class WardenAdministrator
    {
        #region Public-Members

        /// <summary>
        /// Record ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Account ID.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// First name.
        /// </summary>
        public string? FirstName { get; set; } = null;

        /// <summary>
        /// Last name.
        /// </summary>
        public string? LastName { get; set; } = null;

        /// <summary>
        /// Email address.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Telephone number.
        /// </summary>
        public string? Telephone { get; set; } = null;

        /// <summary>
        /// Free-form additional data.
        /// </summary>
        public string? AdditionalData { get; set; } = null;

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
        public WardenAdministrator()
        {
        }

        #endregion
    }
}
