namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Delete audit records older than a time.
    /// </summary>
    public class WardenAuditPruneRequest
    {
        #region Public-Members

        /// <summary>
        /// Delete records created before this time (UTC).
        /// </summary>
        public DateTime? OlderThanUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenAuditPruneRequest()
        {
        }

        #endregion
    }
}
