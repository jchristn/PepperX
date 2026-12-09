namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Outbound rewrite for the S3 surface (W9.4, SB-E5): backend container names become the tenant's bucket names in
    /// the XML elements that carry a bucket (<c>Name</c>, <c>Bucket</c>, <c>BucketName</c>) or a path
    /// (<c>Resource</c>, <c>Location</c>), and in the <c>Location</c> header. Only whole element values and the bucket
    /// segment of paths change, so object keys that happen to contain a backend name are left alone. Thread-safe.
    /// </summary>
    public static class S3ResponseRewriter
    {
        private static readonly Regex _Elements = new Regex("<(Name|Bucket|BucketName|Resource|Location)>([^<]*)</\\1>", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(2));

        /// <summary>
        /// Rewrite an XML body.
        /// </summary>
        /// <param name="xml">Body.</param>
        /// <param name="backendToFrontend">Backend name to frontend name.</param>
        /// <returns>The rewritten body, or the input when nothing matched.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backendToFrontend"/> is null.</exception>
        public static string RewriteXml(string? xml, IReadOnlyDictionary<string, string> backendToFrontend)
        {
            ArgumentNullException.ThrowIfNull(backendToFrontend);
            if (String.IsNullOrEmpty(xml) || backendToFrontend.Count == 0) return xml ?? String.Empty;
            return _Elements.Replace(xml, match =>
            {
                string element = match.Groups[1].Value;
                string text = match.Groups[2].Value;
                string replaced;
                if (element == "Resource" || element == "Location")
                {
                    replaced = RewritePath(text, backendToFrontend);
                }
                else
                {
                    string? frontend;
                    replaced = backendToFrontend.TryGetValue(text, out frontend) ? frontend : text;
                }

                return ReferenceEquals(replaced, text) ? match.Value : "<" + element + ">" + replaced + "</" + element + ">";
            });
        }

        /// <summary>
        /// Rewrite the bucket segment (the first path segment) of a path or URL when it is a backend name
        /// (<c>/wx-abc/key</c>, <c>http://host/wx-abc/key</c>). Later segments (the key) are never changed.
        /// </summary>
        /// <param name="value">Path or URL.</param>
        /// <param name="backendToFrontend">Backend name to frontend name.</param>
        /// <returns>The rewritten value, or the same instance when nothing matched.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backendToFrontend"/> is null.</exception>
        public static string RewritePath(string value, IReadOnlyDictionary<string, string> backendToFrontend)
        {
            ArgumentNullException.ThrowIfNull(backendToFrontend);
            if (String.IsNullOrEmpty(value)) return value;
            int pathStart = 0;
            int scheme = value.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                pathStart = value.IndexOf('/', scheme + 3);
                if (pathStart < 0) return value;
            }
            else if (!value.StartsWith("/", StringComparison.Ordinal))
            {
                return value;
            }

            int segmentStart = pathStart + 1;
            int segmentEnd = segmentStart;
            while (segmentEnd < value.Length && value[segmentEnd] != '/' && value[segmentEnd] != '?') segmentEnd++;
            string segment = value.Substring(segmentStart, segmentEnd - segmentStart);
            string? frontend;
            if (segment.Length == 0 || !backendToFrontend.TryGetValue(segment, out frontend)) return value;
            return value.Substring(0, segmentStart) + frontend + value.Substring(segmentEnd);
        }
    }
}
