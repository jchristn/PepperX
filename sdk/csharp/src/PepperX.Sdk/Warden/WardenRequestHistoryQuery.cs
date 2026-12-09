namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Filters, paging, and ordering for request history. Properties left null are not sent. Tenant callers see only
    /// their own tenant; <see cref="TenantId"/> is for system administrators. The <c>GET</c> list does not accept
    /// <see cref="WardenEnumerationQuery.Search"/> or the creation bounds; enumerate does.
    /// </summary>
    public class WardenRequestHistoryQuery : WardenEnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID (system administrators only), or null.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// User ID, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// HTTP method, or null.
        /// </summary>
        public string? Method { get; set; } = null;

        /// <summary>
        /// Status code, or null.
        /// </summary>
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Case-insensitive path substring, or null.
        /// </summary>
        public string? PathContains { get; set; } = null;

        /// <summary>
        /// Protocol, or null.
        /// </summary>
        public WardenProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Range start (UTC, inclusive), or null.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Range end (UTC, exclusive), or null.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRequestHistoryQuery()
        {
        }

        #endregion
    }
}
