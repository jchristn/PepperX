namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Xml;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;

    /// <summary>
    /// Inspects the XML body of an S3 <c>DeleteObjects</c> request for version IDs (V13.2 in
    /// <c>S3_VERSIONING_PLAN.md</c>): an entry with a <c>VersionId</c> permanently deletes that version, which needs
    /// <c>ObjectVersion:Delete</c>. The inspection is conservative: a <c>VersionId</c> element or attribute anywhere in
    /// the document, compared without regard to case or namespace, counts, and a body that does not parse counts too, so
    /// a body Warden reads differently from the node can only ask for more permission, never less. Document type
    /// definitions are refused and no external resource is resolved. Thread-safe.
    /// </summary>
    public static class S3DeleteObjectsBody
    {
        private const string _VersionId = "VersionId";

        /// <summary>
        /// Whether the body names a version ID (or cannot be read). Version IDs found are added to
        /// <paramref name="versionIds"/>, at most <paramref name="maxVersionIds"/>.
        /// </summary>
        /// <param name="body">The request body as received.</param>
        /// <param name="awsChunked">Whether the body is <c>aws-chunked</c> encoded (<c>Content-Encoding: aws-chunked</c>
        /// or a <c>STREAMING-</c> payload hash); it is decoded first.</param>
        /// <param name="versionIds">Receives the version IDs found.</param>
        /// <param name="maxVersionIds">Most version IDs to add. Minimum 0.</param>
        /// <returns>True when an entry names a version ID or the body cannot be read; false for a readable body without
        /// one, including an empty body.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="versionIds"/> is null.</exception>
        public static bool NamesVersion(ReadOnlyMemory<byte> body, bool awsChunked, List<string> versionIds, int maxVersionIds = 1000)
        {
            ArgumentNullException.ThrowIfNull(versionIds);
            if (body.Length == 0) return false;
            byte[]? document = awsChunked ? DecodeChunked(body) : body.ToArray();
            if (document == null) return true;
            if (document.Length == 0) return false;

            bool found = false;
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.XmlResolver = null;
            settings.IgnoreComments = true;
            settings.IgnoreProcessingInstructions = true;
            settings.CloseInput = true;
            try
            {
                using (XmlReader reader = XmlReader.Create(new MemoryStream(document, false), settings))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element) continue;
                        if (reader.HasAttributes)
                        {
                            for (int i = 0; i < reader.AttributeCount; i++)
                            {
                                reader.MoveToAttribute(i);
                                if (!String.Equals(reader.LocalName, _VersionId, StringComparison.OrdinalIgnoreCase)) continue;
                                found = true;
                                Add(versionIds, reader.Value, maxVersionIds);
                            }

                            reader.MoveToElement();
                        }

                        if (!String.Equals(reader.LocalName, _VersionId, StringComparison.OrdinalIgnoreCase)) continue;
                        found = true;
                        if (reader.IsEmptyElement)
                        {
                            Add(versionIds, String.Empty, maxVersionIds);
                            continue;
                        }

                        Add(versionIds, ReadText(reader), maxVersionIds);
                    }
                }
            }
            catch (XmlException)
            {
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            return found;
        }

        /// <summary>
        /// Whether a request's headers say its body is <c>aws-chunked</c> encoded; the shared rule in
        /// <see cref="AwsChunkedStream.IsAwsChunked"/>.
        /// </summary>
        /// <param name="contentEncoding">The <c>Content-Encoding</c> header, or null.</param>
        /// <param name="contentSha256">The <c>x-amz-content-sha256</c> header, or null.</param>
        /// <returns>True when either names the chunked encoding.</returns>
        public static bool IsAwsChunked(string? contentEncoding, string? contentSha256)
        {
            return AwsChunkedStream.IsAwsChunked(contentEncoding, contentSha256);
        }

        private static string ReadText(XmlReader reader)
        {
            // The element's own text, up to its end tag. Nested elements are not part of the S3 schema; their text is
            // left out (the caller already counts the body as naming a version).
            StringBuilder sb = new StringBuilder();
            int depth = reader.Depth;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Text || reader.NodeType == XmlNodeType.CDATA || reader.NodeType == XmlNodeType.SignificantWhitespace || reader.NodeType == XmlNodeType.Whitespace)
                {
                    if (reader.Depth == depth + 1) sb.Append(reader.Value);
                    continue;
                }

                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) break;
            }

            return sb.ToString().Trim();
        }

        private static void Add(List<string> versionIds, string value, int max)
        {
            if (versionIds.Count < max) versionIds.Add(value);
        }

        private static byte[]? DecodeChunked(ReadOnlyMemory<byte> body)
        {
            // The shared decoder (PepperX.Core.S3, D4); a body it refuses (broken framing, or no terminal chunk) is
            // unreadable.
            using (MemoryStream source = new MemoryStream(body.ToArray(), false))
            using (AwsChunkedStream decoder = new AwsChunkedStream(source))
            using (MemoryStream output = new MemoryStream())
            {
                try
                {
                    decoder.CopyTo(output);
                }
                catch (AwsChunkedFormatException)
                {
                    return null;
                }

                return output.ToArray();
            }
        }
    }
}
