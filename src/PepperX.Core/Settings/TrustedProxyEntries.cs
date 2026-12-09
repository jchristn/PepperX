namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// Validation shared by every trusted proxy list: <see cref="ProxyProtocolSettings.TrustedProxies"/> on the TCP
    /// listeners and the <c>TrustedProxies</c> lists of the HTTP listeners (REST, S3, WebSocket, MCP over HTTP). An
    /// entry is a single address (<c>10.0.0.5</c>, <c>::1</c>) or a CIDR range (<c>172.16.0.0/12</c>,
    /// <c>fd00::/8</c>). Stateless and thread safe.
    /// </summary>
    public static class TrustedProxyEntries
    {
        #region Public-Methods

        /// <summary>
        /// Test whether one entry is an IP address or a CIDR range with a prefix that fits its address family
        /// (0 to 32 for IPv4, 0 to 128 for IPv6).
        /// </summary>
        /// <param name="entry">The entry; null or blank is not valid.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidEntry(string? entry)
        {
            if (String.IsNullOrWhiteSpace(entry)) return false;
            string text = entry.Trim();
            int slash = text.IndexOf('/');
            string address = slash >= 0 ? text.Substring(0, slash) : text;
            IPAddress? parsed;
            if (!IPAddress.TryParse(address, out parsed)) return false;
            if (slash < 0) return true;
            int prefix;
            if (!Int32.TryParse(text.Substring(slash + 1), out prefix)) return false;
            int bits = parsed.AddressFamily == AddressFamily.InterNetworkV6 && !parsed.IsIPv4MappedToIPv6 ? 128 : 32;
            return prefix >= 0 && prefix <= bits;
        }

        /// <summary>
        /// Report the first entry of a list that is not an IP address or CIDR range.
        /// </summary>
        /// <param name="field">Field name for the message, for example <c>Rest.TrustedProxies</c>.</param>
        /// <param name="entries">The entries; null is treated as empty.</param>
        /// <param name="error">Reason naming the field and the entry, when the result is false.</param>
        /// <returns>True when every entry is valid.</returns>
        public static bool Validate(string field, IEnumerable<string>? entries, out string? error)
        {
            if (entries != null)
            {
                foreach (string entry in entries)
                {
                    if (!IsValidEntry(entry))
                    {
                        error = field + ": '" + entry + "' is not an IP address or CIDR range.";
                        return false;
                    }
                }
            }

            error = null;
            return true;
        }

        #endregion
    }
}
