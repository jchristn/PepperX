namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The management API listener (tenants, users, credentials, roles, audit, settings, proxy status), D7.
    /// </summary>
    public class ManagementSettings
    {
        /// <summary>
        /// Address to bind. Default <c>127.0.0.1</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value.Trim();
            }
        }

        /// <summary>
        /// Port. Default 9000, minimum 1, maximum 65535.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65535.</exception>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 1 and 65535.");
                _Port = value;
            }
        }

        /// <summary>
        /// Whether the listener uses TLS. Default false.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Origins allowed by CORS. Default <c>*</c>. Never null.
        /// </summary>
        public List<string> CorsOrigins
        {
            get
            {
                return _CorsOrigins;
            }
            set
            {
                _CorsOrigins = value ?? new List<string>();
            }
        }

        private string _Hostname = "127.0.0.1";
        private int _Port = 9000;
        private List<string> _CorsOrigins = new List<string> { "*" };
    }
}
