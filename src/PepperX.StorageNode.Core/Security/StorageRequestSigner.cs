namespace PepperX.StorageNode.Core.Security
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Signs the requests that controllers send to storage nodes: HMAC-SHA256 over the method, the path, the query, the time, a nonce, the
    /// storage node, and the digest of the body. Thread-safe.
    /// </summary>
    public static class StorageRequestSigner
    {
        /// <summary>
        /// Header with the time of the request, ISO 8601 in UTC.
        /// </summary>
        public const string DateHeader = "x-pepperx-date";

        /// <summary>
        /// Header with a value that no other request has.
        /// </summary>
        public const string NonceHeader = "x-pepperx-nonce";

        /// <summary>
        /// Header with the storage node that the request is for.
        /// </summary>
        public const string StorageNodeHeader = "x-pepperx-storage-node";

        /// <summary>
        /// Header with the SHA-256 of the body.
        /// </summary>
        public const string ContentHeader = "x-pepperx-content-sha256";

        /// <summary>
        /// Header with the signature.
        /// </summary>
        public const string SignatureHeader = "x-pepperx-signature";

        /// <summary>
        /// Stands for any storage node. Accepted for the status only.
        /// </summary>
        public const string AnyStorageNode = "*";

        /// <summary>
        /// Takes the place of the digest when a shard is written. The frames have checksums of their own.
        /// </summary>
        public const string UnsignedPayload = "UNSIGNED-PAYLOAD";

        /// <summary>
        /// SHA-256 of nothing.
        /// </summary>
        public const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        private const string _Version = "PEPPERX-STORAGE-1";

        /// <summary>
        /// Compute a signature.
        /// </summary>
        /// <param name="key">Cluster key.</param>
        /// <param name="method">HTTP method, uppercase.</param>
        /// <param name="path">Path as sent, without the query.</param>
        /// <param name="canonicalQuery">Query, see <see cref="CanonicalizeQuery"/>.</param>
        /// <param name="date">Value of the date header.</param>
        /// <param name="nonce">Value of the nonce header.</param>
        /// <param name="storageNodeId">Value of the storage node header.</param>
        /// <param name="contentSha256">Value of the content header.</param>
        /// <returns>Signature, lowercase hexadecimal.</returns>
        public static string Sign(string key, string method, string path, string canonicalQuery, string date, string nonce, string storageNodeId, string contentSha256)
        {
            string text = String.Join('\n', _Version, method, path, canonicalQuery, date, nonce, storageNodeId, contentSha256);
            return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(text)));
        }

        /// <summary>
        /// Build the headers of a request.
        /// </summary>
        /// <param name="key">Cluster key.</param>
        /// <param name="method">HTTP method, uppercase.</param>
        /// <param name="path">Path as sent, without the query.</param>
        /// <param name="canonicalQuery">Query as sent: encoded and sorted.</param>
        /// <param name="storageNodeId">Storage node that the request is for.</param>
        /// <param name="contentSha256">Digest of the body, or <see cref="UnsignedPayload"/>.</param>
        /// <returns>Headers.</returns>
        public static Dictionary<string, string> CreateHeaders(string key, string method, string path, string canonicalQuery, string storageNodeId, string contentSha256)
        {
            string date = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string nonce = RandomNumberGenerator.GetHexString(32, true);
            return new Dictionary<string, string>(5)
            {
                [DateHeader] = date,
                [NonceHeader] = nonce,
                [StorageNodeHeader] = storageNodeId,
                [ContentHeader] = contentSha256,
                [SignatureHeader] = Sign(key, method, path, canonicalQuery, date, nonce, storageNodeId, contentSha256)
            };
        }

        /// <summary>
        /// Bring a query as received into the order that is signed. Names and values stay as they were encoded.
        /// </summary>
        /// <param name="rawQuery">Query without the question mark, or null.</param>
        /// <returns>Pairs sorted by name, then value.</returns>
        public static string CanonicalizeQuery(string? rawQuery)
        {
            if (String.IsNullOrEmpty(rawQuery)) return String.Empty;
            if (!rawQuery.Contains('&')) return rawQuery;
            string[] pairs = rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries);
            Array.Sort(pairs, ComparePairs);
            return String.Join('&', pairs);
        }

        /// <summary>
        /// Encode a query, sorted as it is signed.
        /// </summary>
        /// <param name="parameters">Parameters. Those with a null value are left out.</param>
        /// <returns>Query without a question mark.</returns>
        public static string EncodeQuery(IEnumerable<KeyValuePair<string, string?>> parameters)
        {
            ArgumentNullException.ThrowIfNull(parameters);
            List<string> pairs = new List<string>();
            foreach (KeyValuePair<string, string?> parameter in parameters)
            {
                if (parameter.Value != null) pairs.Add(Uri.EscapeDataString(parameter.Key) + "=" + Uri.EscapeDataString(parameter.Value));
            }
            pairs.Sort(ComparePairs);
            return String.Join('&', pairs);
        }

        /// <summary>
        /// Check a cluster key.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Whether it has 32 to 512 printable ASCII characters and no spaces.</returns>
        public static bool IsValidKey(string? key)
        {
            if (key == null || key.Length < StorageNodeConstants.MinClusterKeyLength || key.Length > StorageNodeConstants.MaxClusterKeyLength) return false;
            foreach (char c in key)
            {
                if (c <= ' ' || c > '~') return false;
            }
            return true;
        }

        private static int ComparePairs(string a, string b)
        {
            int x = a.IndexOf('=');
            int y = b.IndexOf('=');
            int names = a.AsSpan(0, x < 0 ? a.Length : x).SequenceCompareTo(b.AsSpan(0, y < 0 ? b.Length : y));
            return names != 0 ? names : String.CompareOrdinal(a, b);
        }
    }
}
