namespace PepperX.Core.Helpers
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// The rules every write applies to <see cref="ObjectAttributes"/> before anything is stored (S06): user metadata
    /// names are lowercased and must be HTTP header name characters, names beginning <c>pepperx-</c> are reserved, no
    /// name or value may hold a control character (so none can split a response header), user metadata is capped at
    /// <c>Storage.MaxUserMetadataBytes</c>, a checksum has its algorithm, value, and type together, and a part layout
    /// is well formed. Protocol handlers may call <see cref="Normalize"/> early to refuse a request before reading its
    /// body; the write path calls it again. Thread safe (stateless).
    /// </summary>
    public static class ObjectAttributesRules
    {
        #region Public-Members

        /// <summary>
        /// The reserved user metadata name prefix (<c>pepperx-</c>): PepperX's own S3 headers
        /// (<c>x-amz-meta-pepperx-ttl-seconds</c> and the rest) use it, so it is never stored as user metadata.
        /// </summary>
        public static string ReservedPrefix
        {
            get
            {
                return "pepperx-";
            }
        }

        /// <summary>
        /// Largest content header value accepted, in UTF-8 bytes: 8192, Amazon S3's limit on the request headers
        /// together.
        /// </summary>
        public static int MaxContentHeaderBytes
        {
            get
            {
                return 8192;
            }
        }

        /// <summary>
        /// Largest number of parts in a part layout: 10000, Amazon S3's multipart limit.
        /// </summary>
        public static int MaxParts
        {
            get
            {
                return 10000;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check and normalize attributes for storage. Returns a new instance (the input is not changed), or null when
        /// there is nothing to store. User metadata names are lowercased; an empty content header is treated as unset;
        /// a checksum given without a type is <see cref="ChecksumTypeEnum.FullObject"/>.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <param name="maxUserMetadataBytes">The user metadata limit in bytes (<c>Storage.MaxUserMetadataBytes</c>).</param>
        /// <returns>Normalized attributes, or null.</returns>
        /// <exception cref="ArgumentException">A name or value is malformed or reserved, two names differ only by case,
        /// the checksum is incomplete, or the part layout is malformed.</exception>
        /// <exception cref="UserMetadataTooLargeException">The user metadata exceeds <paramref name="maxUserMetadataBytes"/>.</exception>
        public static ObjectAttributes? Normalize(ObjectAttributes? attributes, int maxUserMetadataBytes)
        {
            if (attributes == null || attributes.IsEmpty) return null;

            ObjectAttributes result = new ObjectAttributes
            {
                ContentDisposition = ContentHeader(attributes.ContentDisposition, "Content-Disposition"),
                ContentEncoding = ContentHeader(attributes.ContentEncoding, "Content-Encoding"),
                ContentLanguage = ContentHeader(attributes.ContentLanguage, "Content-Language"),
                CacheControl = ContentHeader(attributes.CacheControl, "Cache-Control"),
                ExpiresHeader = ContentHeader(attributes.ExpiresHeader, "Expires")
            };

            if (attributes.UserMetadata != null && attributes.UserMetadata.Count > 0)
            {
                Dictionary<string, string> metadata = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> entry in attributes.UserMetadata)
                {
                    string name = (entry.Key ?? String.Empty).Trim().ToLowerInvariant();
                    if (name.Length == 0) throw new ArgumentException("A user metadata name is empty.");
                    foreach (char c in name)
                    {
                        if (!IsTokenChar(c)) throw new ArgumentException("The user metadata name '" + Printable(name) + "' contains a character not allowed in an HTTP header name.");
                    }
                    if (name.StartsWith(ReservedPrefix, StringComparison.Ordinal))
                        throw new ArgumentException("The user metadata name '" + name + "' is reserved: names beginning '" + ReservedPrefix + "' are PepperX's own.");
                    string value = entry.Value ?? String.Empty;
                    RequireNoControl(value, "The value of user metadata '" + name + "'");
                    if (metadata.ContainsKey(name)) throw new ArgumentException("The user metadata name '" + name + "' is given more than once (names are not case sensitive).");
                    metadata[name] = value;
                }
                result.UserMetadata = metadata;
                int bytes = result.UserMetadataBytes();
                if (bytes > maxUserMetadataBytes) throw new UserMetadataTooLargeException(bytes, maxUserMetadataBytes);
            }

            bool hasAlgorithm = attributes.ChecksumAlgorithm.HasValue;
            bool hasValue = !String.IsNullOrEmpty(attributes.ChecksumValue);
            if (hasAlgorithm != hasValue) throw new ArgumentException("A checksum needs both its algorithm and its value.");
            if (!hasAlgorithm && attributes.ChecksumType.HasValue) throw new ArgumentException("A checksum type needs a checksum.");
            if (hasAlgorithm)
            {
                string checksum = attributes.ChecksumValue!;
                foreach (char c in checksum)
                {
                    if (c <= ' ' || c > '~') throw new ArgumentException("The checksum value is not printable ASCII.");
                }
                result.ChecksumAlgorithm = attributes.ChecksumAlgorithm;
                result.ChecksumValue = checksum;
                result.ChecksumType = attributes.ChecksumType ?? ChecksumTypeEnum.FullObject;
            }

            if (attributes.PartSizes != null && attributes.PartSizes.Count > 0)
            {
                if (attributes.PartSizes.Count > MaxParts) throw new ArgumentException("A part layout has at most " + MaxParts + " parts.");
                foreach (long size in attributes.PartSizes)
                {
                    if (size < 0) throw new ArgumentException("A part size is negative.");
                }
                result.PartSizes = new List<long>(attributes.PartSizes);
                if (attributes.PartChecksums != null && attributes.PartChecksums.Count > 0)
                {
                    if (attributes.PartChecksums.Count != attributes.PartSizes.Count) throw new ArgumentException("A part layout has a checksum for some parts but not all.");
                    foreach (string partChecksum in attributes.PartChecksums)
                    {
                        if (String.IsNullOrEmpty(partChecksum)) throw new ArgumentException("A part checksum is empty.");
                        RequireNoControl(partChecksum, "A part checksum");
                    }
                    result.PartChecksums = new List<string>(attributes.PartChecksums);
                }
            }
            else if (attributes.PartChecksums != null && attributes.PartChecksums.Count > 0)
            {
                throw new ArgumentException("Part checksums need a part layout.");
            }

            if (result.ChecksumType == ChecksumTypeEnum.Composite && result.PartSizes == null)
                throw new ArgumentException("A composite checksum needs a part layout.");

            return ObjectAttributes.NullIfEmpty(result);
        }

        /// <summary>
        /// Check that a part layout describes an object of <paramref name="sizeBytes"/> bytes (its sizes sum to it).
        /// </summary>
        /// <param name="attributes">Normalized attributes, or null.</param>
        /// <param name="sizeBytes">The object's size in bytes.</param>
        /// <exception cref="ArgumentException">The part sizes do not sum to <paramref name="sizeBytes"/>.</exception>
        public static void RequireLayoutMatches(ObjectAttributes? attributes, long sizeBytes)
        {
            if (attributes == null || attributes.PartSizes == null) return;
            long total = 0;
            foreach (long size in attributes.PartSizes) total += size;
            if (total != sizeBytes)
                throw new ArgumentException("The part sizes sum to " + total + " bytes but the object is " + sizeBytes + " bytes.");
        }

        #endregion

        #region Private-Methods

        private static string? ContentHeader(string? value, string name)
        {
            if (String.IsNullOrEmpty(value)) return null;
            RequireNoControl(value, name);
            if (System.Text.Encoding.UTF8.GetByteCount(value) > MaxContentHeaderBytes)
                throw new ArgumentException(name + " exceeds " + MaxContentHeaderBytes + " bytes.");
            return value;
        }

        private static void RequireNoControl(string value, string what)
        {
            foreach (char c in value)
            {
                if (c == '\t') continue;
                if (Char.IsControl(c)) throw new ArgumentException(what + " contains a control character.");
            }
        }

        private static bool IsTokenChar(char c)
        {
            // RFC 9110 tchar.
            if (c >= 'a' && c <= 'z') return true;
            if (c >= 'A' && c <= 'Z') return true;
            if (c >= '0' && c <= '9') return true;
            switch (c)
            {
                case '!':
                case '#':
                case '$':
                case '%':
                case '&':
                case '\'':
                case '*':
                case '+':
                case '-':
                case '.':
                case '^':
                case '_':
                case '`':
                case '|':
                case '~':
                    return true;
                default:
                    return false;
            }
        }

        private static string Printable(string value)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (char c in value) sb.Append(Char.IsControl(c) ? '?' : c);
            return sb.ToString();
        }

        #endregion
    }
}
