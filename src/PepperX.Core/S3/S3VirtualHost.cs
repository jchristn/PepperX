namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Virtual-hosted-style addressing (S17), shared by the node and Warden: a request whose <c>Host</c> is
    /// <c>{bucket}.{base domain}</c> addresses that bucket, with the whole path as the key. A <c>Host</c> equal to a base
    /// domain, or matching none, is path-style, as Amazon S3 serves path-style on its own endpoint. Base domains are
    /// compared without regard to case, without a port, and without a trailing dot. Thread-safe (stateless).
    /// </summary>
    public static class S3VirtualHost
    {
        /// <summary>
        /// Normalize a configured base domain: trimmed, lowercased, a leading <c>*.</c> or <c>.</c> and a trailing
        /// <c>.</c> removed (<c>*.S3.Example.com.</c> becomes <c>s3.example.com</c>).
        /// </summary>
        /// <param name="domain">Domain, or null.</param>
        /// <returns>The normalized domain, or an empty string for null or blank input. Never null.</returns>
        public static string Normalize(string? domain)
        {
            if (String.IsNullOrWhiteSpace(domain)) return String.Empty;
            string value = domain.Trim().ToLowerInvariant();
            if (value.StartsWith("*.", StringComparison.Ordinal)) value = value.Substring(2);
            value = value.TrimStart('.').TrimEnd('.');
            return value;
        }

        /// <summary>
        /// Report a base domain that cannot be one: a scheme, port, path, wildcard other than a leading <c>*.</c>, or
        /// a label that is empty, longer than 63 characters, or has characters other than letters, digits, and hyphens.
        /// An IP address is refused too, since a bucket cannot be a label of one.
        /// </summary>
        /// <param name="field">Setting name, for the message.</param>
        /// <param name="domains">Configured domains, or null (valid).</param>
        /// <param name="error">Reason when the result is false; null otherwise.</param>
        /// <returns>True when every entry is a usable base domain.</returns>
        public static bool Validate(string field, IEnumerable<string>? domains, out string? error)
        {
            error = null;
            if (domains == null) return true;
            foreach (string? raw in domains)
            {
                string domain = Normalize(raw);
                if (domain.Length == 0 || domain.Length > 253 || !IsHostname(domain) || System.Net.IPAddress.TryParse(domain, out _))
                {
                    error = field + " entry '" + raw + "' is not a domain name (for example s3.example.com: no scheme, port, or path).";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Find the base domain a host is a bucket of: the longest base domain the host ends with, after a dot.
        /// </summary>
        /// <param name="host">Host, with or without a port.</param>
        /// <param name="domains">Normalized base domains (<see cref="Normalize"/>), or null.</param>
        /// <returns>The base domain, or null when the host is a base domain itself, an IP address, or matches none.</returns>
        public static string? MatchBaseDomain(string? host, IEnumerable<string>? domains)
        {
            string? bucket;
            string? domain;
            return TryGetBucket(host, domains, out bucket, out domain) ? domain : null;
        }

        /// <summary>
        /// The bucket a virtual-hosted request names: the part of the host before the longest base domain it ends with. A
        /// host with a character other than a letter, digit, hyphen, or dot names no bucket.
        /// </summary>
        /// <param name="host">Host, with or without a port.</param>
        /// <param name="domains">Normalized base domains (<see cref="Normalize"/>), or null.</param>
        /// <param name="bucket">The bucket (lowercase), or null.</param>
        /// <param name="domain">The matched base domain, or null.</param>
        /// <returns>True when the request is virtual-hosted.</returns>
        public static bool TryGetBucket(string? host, IEnumerable<string>? domains, out string? bucket, out string? domain)
        {
            bucket = null;
            domain = null;
            if (String.IsNullOrWhiteSpace(host) || domains == null) return false;
            string name = StripPort(host.Trim()).TrimEnd('.').ToLowerInvariant();
            if (name.Length == 0 || System.Net.IPAddress.TryParse(name.Trim('[', ']'), out _)) return false;
            foreach (char c in name)
            {
                // A host name only: anything else in a Host header is never a bucket.
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '.';
                if (!ok) return false;
            }

            foreach (string candidate in domains)
            {
                if (String.IsNullOrEmpty(candidate)) continue;
                if (name.Length <= candidate.Length + 1) continue;
                if (!name.EndsWith(candidate, StringComparison.Ordinal) || name[name.Length - candidate.Length - 1] != '.') continue;
                if (domain != null && candidate.Length <= domain.Length) continue;
                domain = candidate;
                bucket = name.Substring(0, name.Length - candidate.Length - 1);
            }

            return domain != null;
        }

        /// <summary>
        /// Normalize a list of base domains, dropping blanks and duplicates.
        /// </summary>
        /// <param name="domains">Domains, or null.</param>
        /// <returns>The normalized list. Never null.</returns>
        public static List<string> NormalizeAll(IEnumerable<string>? domains)
        {
            List<string> result = new List<string>();
            if (domains == null) return result;
            foreach (string? raw in domains)
            {
                string domain = Normalize(raw);
                if (domain.Length > 0 && !result.Contains(domain)) result.Add(domain);
            }

            return result;
        }

        private static string StripPort(string host)
        {
            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                int close = host.IndexOf(']');
                return close < 0 ? host : host.Substring(0, close + 1);
            }

            int colon = host.IndexOf(':');
            if (colon < 0 || host.IndexOf(':', colon + 1) >= 0) return host;
            return host.Substring(0, colon);
        }

        private static bool IsHostname(string domain)
        {
            foreach (string label in domain.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-') return false;
                foreach (char c in label)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) return false;
                }
            }

            return true;
        }
    }
}
