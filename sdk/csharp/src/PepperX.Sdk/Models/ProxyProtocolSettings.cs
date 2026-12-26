namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// PROXY protocol on a listener: which load balancers may say what a client's address is.
    /// </summary>
    public class ProxyProtocolSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether a PROXY protocol header is accepted from the trusted proxies (<c>ProxyProtocol.Enabled</c>).
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Addresses and CIDR ranges that may send a header (<c>ProxyProtocol.TrustedProxies</c>).
        /// </summary>
        public List<string> TrustedProxies
        {
            get
            {
                return _TrustedProxies;
            }
            set
            {
                _TrustedProxies = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Milliseconds a header may take to finish once it has started (<c>ProxyProtocol.HeaderTimeoutMs</c>).
        /// </summary>
        public int HeaderTimeoutMs { get; set; } = 5000;

        #endregion

        #region Private-Members

        private List<string> _TrustedProxies = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ProxyProtocolSettings()
        {
        }

        #endregion
    }
}
