namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// An explicit mapping from a Kerberos principal of a realm to a user.
    /// </summary>
    public class WardenKerberosPrincipalMap
    {
        #region Public-Members

        /// <summary>
        /// Mapping ID (<c>kpm_...</c>).
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Realm ID.
        /// </summary>
        public string RealmId { get; set; } = String.Empty;

        /// <summary>
        /// Principal without the realm, for example <c>alice</c> or <c>host/client.example</c>.
        /// </summary>
        public string Principal { get; set; } = String.Empty;

        /// <summary>
        /// User the principal authenticates as.
        /// </summary>
        public string UserId { get; set; } = String.Empty;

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
        public WardenKerberosPrincipalMap()
        {
        }

        #endregion
    }
}
