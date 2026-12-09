namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The parsed request target (<c>AUTHENTICATION.md</c>, URL Context). Empty for protocols without URLs (RESP,
    /// MCP over TCP), whose builders fill <see cref="ResourceIds"/> from the command instead.
    /// </summary>
    public class UrlContext
    {
        /// <summary>
        /// Host as the client sent it, lowercase and without the port, or null.
        /// </summary>
        public string? Host { get; set; } = null;

        /// <summary>
        /// <c>http</c> or <c>https</c> as the client saw it (after trusted forwarding headers), or null.
        /// </summary>
        public string? Scheme { get; set; } = null;

        /// <summary>
        /// Path without the query string, or an empty string.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Decoded path segments. Never null.
        /// </summary>
        public List<string> Segments
        {
            get
            {
                return _Segments;
            }
            set
            {
                _Segments = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Query parameters; repeated names keep their last value. Never null.
        /// </summary>
        public Dictionary<string, string> Query
        {
            get
            {
                return _Query;
            }
            set
            {
                _Query = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        /// <summary>
        /// Resource identifiers extracted by the protocol's builder, such as <c>container</c> and <c>key</c>. Never null.
        /// </summary>
        public Dictionary<string, string> ResourceIds
        {
            get
            {
                return _ResourceIds;
            }
            set
            {
                _ResourceIds = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        private List<string> _Segments = new List<string>();
        private Dictionary<string, string> _Query = new Dictionary<string, string>(StringComparer.Ordinal);
        private Dictionary<string, string> _ResourceIds = new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
