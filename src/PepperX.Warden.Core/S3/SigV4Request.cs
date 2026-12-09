namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The parts of an HTTP request that AWS Signature Version 4 covers, as received: the method, the raw path and
    /// query (still percent-encoded), and the headers. Each surface's builder fills one. Not thread-safe.
    /// </summary>
    public class SigV4Request
    {
        /// <summary>
        /// HTTP method, uppercase. Default <c>GET</c>.
        /// </summary>
        public string Method { get; set; } = "GET";

        /// <summary>
        /// Path as received, percent-encoded, without the query. Default <c>/</c>.
        /// </summary>
        public string RawPath
        {
            get
            {
                return _RawPath;
            }
            set
            {
                _RawPath = String.IsNullOrEmpty(value) ? "/" : value;
            }
        }

        /// <summary>
        /// Query string as received, percent-encoded, without the leading <c>?</c>. Never null.
        /// </summary>
        public string RawQuery
        {
            get
            {
                return _RawQuery;
            }
            set
            {
                _RawQuery = value == null ? String.Empty : (value.StartsWith("?", StringComparison.Ordinal) ? value.Substring(1) : value);
            }
        }

        /// <summary>
        /// Headers, case-insensitive; a header sent more than once holds its values joined with commas. Never null.
        /// </summary>
        public Dictionary<string, string> Headers
        {
            get
            {
                return _Headers;
            }
            set
            {
                _Headers = value == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Read a header.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>The value, or null when absent.</returns>
        public string? Header(string name)
        {
            string? value;
            return _Headers.TryGetValue(name, out value) ? value : null;
        }

        private string _RawPath = "/";
        private string _RawQuery = String.Empty;
        private Dictionary<string, string> _Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
