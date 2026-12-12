namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Text;
    using PepperX.Core.S3;

    /// <summary>
    /// A parsed <c>x-amz-copy-source</c> header (<c>CopyObject</c>, <c>UploadPartCopy</c>): the source bucket, decoded,
    /// and the rest (key and an optional <c>?versionId=</c>) exactly as sent, so the rewrite (W9.3) changes only the
    /// bucket. Not thread-safe.
    /// </summary>
    public class S3CopySource
    {
        /// <summary>
        /// Source bucket (frontend name), decoded.
        /// </summary>
        public string Bucket { get; set; } = String.Empty;

        /// <summary>
        /// The key and any version suffix, as sent (still encoded).
        /// </summary>
        public string RawRemainder { get; set; } = String.Empty;

        /// <summary>
        /// The separator between bucket and key as sent: <c>/</c>, or <c>%2F</c> when the client encoded the whole value.
        /// </summary>
        public string Separator { get; set; } = "/";

        /// <summary>
        /// The leading slash as sent (<c>/</c> or <c>%2F</c>), or empty when there was none.
        /// </summary>
        public string Prefix { get; set; } = String.Empty;

        /// <summary>
        /// Parse a header value.
        /// </summary>
        /// <param name="value">Header value.</param>
        /// <returns>The source, or null when malformed (no bucket or key, or an access point ARN).</returns>
        public static S3CopySource? Parse(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string raw = value.Trim();
            if (raw.StartsWith("arn:", StringComparison.OrdinalIgnoreCase)) return null;
            S3CopySource source = new S3CopySource();
            if (raw.StartsWith("/", StringComparison.Ordinal))
            {
                source.Prefix = "/";
                raw = raw.Substring(1);
            }
            else if (raw.StartsWith("%2F", StringComparison.OrdinalIgnoreCase))
            {
                source.Prefix = raw.Substring(0, 3);
                raw = raw.Substring(3);
            }

            int slash = raw.IndexOf('/');
            int encoded = raw.IndexOf("%2F", StringComparison.OrdinalIgnoreCase);
            int width = 1;
            if (encoded >= 0 && (slash < 0 || encoded < slash))
            {
                slash = encoded;
                width = 3;
            }

            if (slash <= 0 || slash + width >= raw.Length) return null;
            source.Bucket = Encoding.UTF8.GetString(SigV4.PercentDecode(raw.Substring(0, slash)));
            source.Separator = raw.Substring(slash, width);
            source.RawRemainder = raw.Substring(slash + width);
            if (source.Bucket.Length == 0) return null;
            return source;
        }

        /// <summary>
        /// The header value naming another bucket, the rest unchanged.
        /// </summary>
        /// <param name="bucket">Bucket name to put in (the backend name).</param>
        /// <returns>The header value.</returns>
        public string Rewrite(string bucket)
        {
            return Prefix + bucket + Separator + RawRemainder;
        }
    }
}
