namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;

    /// <summary>
    /// Request headers carried in the query of a Signature Version 4 presigned URL, for Warden. Presigners such as the AWS
    /// SDK for JavaScript v3 move the <c>x-amz-*</c> headers of the request they sign (<c>x-amz-meta-*</c>,
    /// <c>x-amz-checksum-*</c>, <c>x-amz-acl</c>, <c>x-amz-tagging</c>, <c>x-amz-copy-source</c>, ...) into the query, where
    /// Amazon S3 reads them as headers. S3Server does the same for a node (<c>ApplyPresignedQueryHeaders</c>); Warden
    /// decides on and rewrites headers, so it moves them itself and forwards a query without them. Thread-safe.
    /// </summary>
    public static class S3PresignedHeaders
    {
        #region Private-Members

        private const string _Prefix = "x-amz-";

        // Read from where Signature Version 4 puts them: the signature itself and the framing of the signed payload.
        private static readonly HashSet<string> _NotHeaders = new HashSet<string>(SigV4Presign.QueryParameters, StringComparer.OrdinalIgnoreCase)
        {
            "x-amz-content-sha256",
            "x-amz-decoded-content-length",
            "x-amz-trailer"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Copy the header-bearing query parameters of a presigned URL into <paramref name="headers"/>. The query is covered
        /// by the signature, so its value replaces a header of the same name the client added unsigned; a header named in
        /// <c>X-Amz-SignedHeaders</c> is covered too and left as sent. Does nothing for a request that is not presigned or
        /// has an <c>Authorization</c> header.
        /// </summary>
        /// <param name="rawQuery">Query as received, with or without the leading <c>?</c>; null is empty.</param>
        /// <param name="headers">Request headers, changed in place.</param>
        /// <param name="invalid">The name of a parameter whose value has a control character, which no header can carry
        /// (nothing is copied then), or null.</param>
        /// <returns>The names set. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static List<string> Apply(string? rawQuery, NameValueCollection headers, out string? invalid)
        {
            ArgumentNullException.ThrowIfNull(headers);
            invalid = null;
            List<string> names = new List<string>();
            if (!String.IsNullOrEmpty(headers["authorization"]) || !SigV4Presign.IsPresigned(rawQuery)) return names;

            HashSet<string> signed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in Parts(rawQuery))
            {
                int equals = part.IndexOf('=');
                string name = NameOf(part);
                string value = equals < 0 ? String.Empty : Decode(part.Substring(equals + 1));
                if (name.Equals("x-amz-signedheaders", StringComparison.OrdinalIgnoreCase)) signed.UnionWith(value.Split(';'));
                if (!IsHeader(name)) continue;
                if (HasControl(name) || HasControl(value))
                {
                    invalid = name;
                    return names;
                }

                found[name] = found.TryGetValue(name, out string? earlier) ? earlier + "," + value : value;
            }

            foreach (KeyValuePair<string, string> header in found)
            {
                if (signed.Contains(header.Key)) continue;
                headers.Set(header.Key, header.Value);
                names.Add(header.Key);
            }

            return names;
        }

        /// <summary>
        /// A query without its header-bearing <c>x-amz-*</c> parameters, whether or not the request is presigned, so that
        /// nothing behind Warden can read one Warden did not decide on (an <c>x-amz-copy-source</c> naming another
        /// tenant's bucket, for example). Every other parameter is kept as sent.
        /// </summary>
        /// <param name="rawQuery">Query as received, with or without the leading <c>?</c>; null is empty.</param>
        /// <returns>The query without a leading <c>?</c>, or null when there is nothing to remove.</returns>
        public static string? Strip(string? rawQuery)
        {
            StringBuilder kept = new StringBuilder();
            bool removed = false;
            foreach (string part in Parts(rawQuery))
            {
                if (IsHeader(NameOf(part)))
                {
                    removed = true;
                    continue;
                }

                if (kept.Length > 0) kept.Append('&');
                kept.Append(part);
            }

            return removed ? kept.ToString() : null;
        }

        #endregion

        #region Private-Methods

        private static string[] Parts(string? rawQuery)
        {
            return (rawQuery ?? String.Empty).TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        }

        private static string NameOf(string part)
        {
            int equals = part.IndexOf('=');
            return Decode(equals < 0 ? part : part.Substring(0, equals));
        }

        private static bool IsHeader(string name)
        {
            return name.StartsWith(_Prefix, StringComparison.OrdinalIgnoreCase) && !_NotHeaders.Contains(name);
        }

        private static string Decode(string value)
        {
            return Encoding.UTF8.GetString(SigV4.PercentDecode(value));
        }

        private static bool HasControl(string value)
        {
            foreach (char c in value)
            {
                if (Char.IsControl(c) && c != '\t') return true;
            }

            return false;
        }

        #endregion
    }
}
