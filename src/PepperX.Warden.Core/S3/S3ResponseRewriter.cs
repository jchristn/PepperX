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
            return RewriteXml(xml, backendToFrontend, null);
        }

        /// <summary>
        /// Rewrite an XML body for a request in either addressing style (S17.3).
        /// </summary>
        /// <param name="xml">Body.</param>
        /// <param name="backendToFrontend">Backend name to frontend name.</param>
        /// <param name="virtualBackend">For a virtual-hosted request, the backend name of the bucket its host names:
        /// a <c>Resource</c> or <c>Location</c> path in that bucket loses its bucket segment (<c>/wx-abc/key</c> becomes
        /// <c>/key</c>), since the host already names the bucket. Null for a path-style request.</param>
        /// <returns>The rewritten body, or the input when nothing matched.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backendToFrontend"/> is null.</exception>
        public static string RewriteXml(string? xml, IReadOnlyDictionary<string, string> backendToFrontend, string? virtualBackend)
        {
            return RewriteXml(xml, backendToFrontend, virtualBackend, null);
        }

        /// <summary>
        /// Rewrite an XML body for a request in either addressing style (S17.3), with the origin the client addressed.
        /// </summary>
        /// <param name="xml">Body.</param>
        /// <param name="backendToFrontend">Backend name to frontend name.</param>
        /// <param name="virtualBackend">For a virtual-hosted request, the backend name of the bucket its host names, or
        /// null (see <see cref="RewriteXml(string?, IReadOnlyDictionary{string, string}, string?)"/>).</param>
        /// <param name="publicOrigin">The scheme and authority the client sent the request to
        /// (<c>https://photos.s3.example.com</c>), or null. An absolute <c>Location</c> element (a completed multipart
        /// upload's, which the node builds from the Host it was sent) gets this origin in place of the node's, so the
        /// client sees the URL Amazon S3 would give it (S01.4).</param>
        /// <returns>The rewritten body, or the input when nothing matched.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backendToFrontend"/> is null.</exception>
        public static string RewriteXml(string? xml, IReadOnlyDictionary<string, string> backendToFrontend, string? virtualBackend, string? publicOrigin)
        {
            ArgumentNullException.ThrowIfNull(backendToFrontend);
            if (String.IsNullOrEmpty(xml) || backendToFrontend.Count == 0) return xml ?? String.Empty;
            return _Elements.Replace(xml, match =>
            {
                string element = match.Groups[1].Value;
                string text = match.Groups[2].Value;
                string replaced;
                if (element == "Location")
                {
                    replaced = ReplaceOrigin(RewritePath(text, backendToFrontend, virtualBackend), publicOrigin);
                }
                else if (element == "Resource")
                {
                    replaced = RewritePath(text, backendToFrontend, virtualBackend);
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
            return RewritePath(value, backendToFrontend, null);
        }

        /// <summary>
        /// Rewrite the bucket segment of a path or URL for a request in either addressing style (S17.3): a backend name
        /// becomes its frontend name, except that on a virtual-hosted request the segment that is
        /// <paramref name="virtualBackend"/> is removed (<c>/wx-abc/key</c> becomes <c>/key</c>, <c>/wx-abc</c> becomes
        /// <c>/</c>), since the host already names the bucket.
        /// </summary>
        /// <param name="value">Path or URL.</param>
        /// <param name="backendToFrontend">Backend name to frontend name.</param>
        /// <param name="virtualBackend">Backend name of a virtual-hosted request's bucket, or null.</param>
        /// <returns>The rewritten value, or the same instance when nothing matched.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backendToFrontend"/> is null.</exception>
        public static string RewritePath(string value, IReadOnlyDictionary<string, string> backendToFrontend, string? virtualBackend)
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
            if (segment.Length > 0 && virtualBackend != null && String.Equals(segment, virtualBackend, StringComparison.Ordinal))
            {
                string rest = value.Substring(segmentEnd);
                if (rest.Length == 0 || rest[0] == '?') rest = "/" + rest;
                return value.Substring(0, pathStart) + rest;
            }

            string? frontend;
            if (segment.Length == 0 || !backendToFrontend.TryGetValue(segment, out frontend)) return value;
            return value.Substring(0, segmentStart) + frontend + value.Substring(segmentEnd);
        }

        /// <summary>
        /// Rewrite the <c>bucket</c> query parameter of a POST upload's <c>success_action_redirect</c> (S20), which the node
        /// fills with the backend name, to the frontend name. The rest of the URL (the page's own) is not changed.
        /// </summary>
        /// <param name="value">The redirect URL.</param>
        /// <param name="backendToFrontend">Backend name to frontend name.</param>
        /// <returns>The rewritten value, or the same instance when nothing matched.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backendToFrontend"/> is null.</exception>
        public static string RewriteRedirectBucket(string value, IReadOnlyDictionary<string, string> backendToFrontend)
        {
            ArgumentNullException.ThrowIfNull(backendToFrontend);
            if (String.IsNullOrEmpty(value)) return value;
            int query = value.IndexOf('?');
            if (query < 0) return value;
            string[] pairs = value.Substring(query + 1).Split('&');
            bool changed = false;
            for (int i = 0; i < pairs.Length; i++)
            {
                if (!pairs[i].StartsWith("bucket=", StringComparison.Ordinal)) continue;
                string? frontend;
                if (backendToFrontend.TryGetValue(Uri.UnescapeDataString(pairs[i].Substring(7)), out frontend))
                {
                    pairs[i] = "bucket=" + Uri.EscapeDataString(frontend);
                    changed = true;
                }
            }

            return changed ? value.Substring(0, query + 1) + String.Join("&", pairs) : value;
        }

        /// <summary>
        /// Replace the scheme and authority of an absolute URL (<c>http://127.0.0.1:8001/photos/key</c>) with
        /// <paramref name="origin"/> (<c>https://warden.example.com</c>). A relative path, or a null or empty origin,
        /// is returned unchanged.
        /// </summary>
        /// <param name="value">URL or path.</param>
        /// <param name="origin">Scheme and authority, without a trailing slash, or null.</param>
        /// <returns>The rewritten value, or the same instance when nothing changed.</returns>
        public static string ReplaceOrigin(string value, string? origin)
        {
            if (String.IsNullOrEmpty(value) || String.IsNullOrEmpty(origin)) return value;
            int scheme = value.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0) return value;
            int pathStart = value.IndexOf('/', scheme + 3);
            string rest = pathStart < 0 ? "/" : value.Substring(pathStart);
            string replaced = origin.TrimEnd('/') + rest;
            return String.Equals(replaced, value, StringComparison.Ordinal) ? value : replaced;
        }
    }
}
