namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// PROXY protocol (v1 and v2) from a load balancer, so audit records and the tenant check see the client's address.
    /// Properties left null keep their values.
    /// </summary>
    public class WardenProxyProtocolSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the PROXY protocol header is expected, or null.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Addresses or networks of the proxies trusted to send the header, or null.
        /// </summary>
        public List<string>? TrustedProxies { get; set; } = null;

        /// <summary>
        /// Longest wait for the header, in milliseconds, or null.
        /// </summary>
        public int? HeaderTimeoutMs { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenProxyProtocolSettings()
        {
        }

        #endregion
    }
}
