namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security;
    using System.Text;

    /// <summary>
    /// S3-shaped XML bodies Warden writes itself: the <c>Error</c> document and the <c>ListAllMyBucketsResult</c> of
    /// <c>ListBuckets</c> (W9.4). Thread-safe.
    /// </summary>
    public static class S3Xml
    {
        /// <summary>
        /// Content type of every S3 XML body.
        /// </summary>
        public const string ContentType = "application/xml";

        /// <summary>
        /// The S3 namespace.
        /// </summary>
        public const string Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";

        /// <summary>
        /// Build an <c>Error</c> document.
        /// </summary>
        /// <param name="code">S3 error code.</param>
        /// <param name="message">Message.</param>
        /// <param name="resource">Resource (the frontend path), or null.</param>
        /// <param name="requestId">Request ID, or null.</param>
        /// <returns>The XML.</returns>
        public static string Error(string code, string message, string? resource, string? requestId)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append("<Error><Code>").Append(Escape(code)).Append("</Code>");
            sb.Append("<Message>").Append(Escape(message)).Append("</Message>");
            if (!String.IsNullOrEmpty(resource)) sb.Append("<Resource>").Append(Escape(resource)).Append("</Resource>");
            if (!String.IsNullOrEmpty(requestId)) sb.Append("<RequestId>").Append(Escape(requestId)).Append("</RequestId>");
            sb.Append("</Error>");
            return sb.ToString();
        }

        /// <summary>
        /// Build a <c>ListAllMyBucketsResult</c> with frontend names only.
        /// </summary>
        /// <param name="ownerId">Owner ID (the tenant).</param>
        /// <param name="ownerName">Owner display name.</param>
        /// <param name="buckets">Buckets.</param>
        /// <returns>The XML.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buckets"/> is null.</exception>
        public static string ListBuckets(string ownerId, string ownerName, IEnumerable<S3BucketMapping> buckets)
        {
            ArgumentNullException.ThrowIfNull(buckets);
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append("<ListAllMyBucketsResult xmlns=\"").Append(Namespace).Append("\">");
            sb.Append("<Owner><ID>").Append(Escape(ownerId)).Append("</ID><DisplayName>").Append(Escape(ownerName)).Append("</DisplayName></Owner>");
            sb.Append("<Buckets>");
            foreach (S3BucketMapping bucket in buckets)
            {
                DateTime created = bucket.CreatedUtc.Kind == DateTimeKind.Utc ? bucket.CreatedUtc : bucket.CreatedUtc.ToUniversalTime();
                sb.Append("<Bucket><Name>").Append(Escape(bucket.Name)).Append("</Name>");
                sb.Append("<CreationDate>").Append(created.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)).Append("</CreationDate></Bucket>");
            }

            sb.Append("</Buckets></ListAllMyBucketsResult>");
            return sb.ToString();
        }

        /// <summary>
        /// Escape text for XML content.
        /// </summary>
        /// <param name="value">Text, or null.</param>
        /// <returns>The escaped text; empty for null.</returns>
        public static string Escape(string? value)
        {
            if (String.IsNullOrEmpty(value)) return String.Empty;
            return SecurityElement.Escape(value) ?? String.Empty;
        }
    }
}
