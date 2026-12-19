namespace PepperX.StorageNode.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Settings;

    /// <summary>
    /// Checks the signatures of requests on a storage node. Thread-safe.
    /// </summary>
    public class StorageRequestVerifier
    {
        private readonly StorageNodeAuthSettings _Settings;
        private readonly string _StorageNodeId;
        // Nonces of requests that change something, with the time when each may be forgotten.
        private readonly ConcurrentDictionary<string, DateTime> _Nonces = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private long _NextPruneTicks = DateTime.UtcNow.Ticks;

        /// <summary>
        /// Instantiate the verifier.
        /// </summary>
        /// <param name="settings">Keys.</param>
        /// <param name="storageNodeId">This storage node.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public StorageRequestVerifier(StorageNodeAuthSettings settings, string storageNodeId)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _StorageNodeId = storageNodeId ?? throw new ArgumentNullException(nameof(storageNodeId));
        }

        /// <summary>
        /// Check a request.
        /// </summary>
        /// <param name="method">HTTP method, uppercase.</param>
        /// <param name="path">Path as received.</param>
        /// <param name="rawQuery">Query as received.</param>
        /// <param name="header">Gives the value of a header, or null.</param>
        /// <param name="allowAnyNode">Whether the request may be for any storage node.</param>
        /// <param name="allowUnsignedPayload">Whether the body may be unsigned.</param>
        /// <returns>The key that the request was signed with.</returns>
        /// <exception cref="StorageNodeException">The request is refused.</exception>
        public ClusterKeyMatchEnum Verify(string method, string path, string? rawQuery, Func<string, string?> header, bool allowAnyNode, bool allowUnsignedPayload)
        {
            ArgumentNullException.ThrowIfNull(header);
            string date = Required(header, StorageRequestSigner.DateHeader);
            string nonce = Required(header, StorageRequestSigner.NonceHeader);
            string node = Required(header, StorageRequestSigner.StorageNodeHeader);
            string content = Required(header, StorageRequestSigner.ContentHeader);
            string signature = Required(header, StorageRequestSigner.SignatureHeader);

            DateTime now = DateTime.UtcNow;
            if (!DateTime.TryParseExact(date, new string[] { "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-ddTHH:mm:ss.FFFFFFFZ" }, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime sent))
                throw Refused(StorageRequestSigner.DateHeader + " is not a time such as 2026-12-19T15:04:05Z.");
            double skew = Math.Abs((now - sent).TotalSeconds);
            if (skew > _Settings.ClockSkewSeconds)
                throw Refused(StorageRequestSigner.DateHeader + " is " + (long)skew + " seconds from this storage node's clock, and the limit is " + _Settings.ClockSkewSeconds + ". Synchronize the clocks (NTP).");
            if (!IsNonce(nonce)) throw Refused(StorageRequestSigner.NonceHeader + " is 16 to 128 letters, digits, underscores, or hyphens.");

            string query = StorageRequestSigner.CanonicalizeQuery(rawQuery);
            ClusterKeyMatchEnum match;
            if (Matches(_Settings.ClusterKey, method, path, query, date, nonce, node, content, signature)) match = ClusterKeyMatchEnum.Current;
            else if (!String.IsNullOrEmpty(_Settings.PreviousClusterKey) && Matches(_Settings.PreviousClusterKey, method, path, query, date, nonce, node, content, signature)) match = ClusterKeyMatchEnum.Previous;
            else throw Refused("The signature does not match. Check that Storage.Distributed.ClusterKey on the controller equals Auth.ClusterKey here.");

            if (!String.Equals(node, _StorageNodeId, StringComparison.Ordinal) && !(allowAnyNode && node == StorageRequestSigner.AnyStorageNode))
                throw new StorageNodeException(StorageNodeErrorEnum.WrongStorageNode, "This is storage node " + _StorageNodeId + ", not " + node + ". The address was reused; resolve the seeds again.");
            if (content == StorageRequestSigner.UnsignedPayload && !allowUnsignedPayload)
                throw Refused("UNSIGNED-PAYLOAD is accepted only when writing a shard. Send the SHA-256 of the body.");
            if (method != "GET" && method != "HEAD" && !_Nonces.TryAdd(nonce, now.AddSeconds(2 * _Settings.ClockSkewSeconds)))
                throw Refused("This nonce was already used. Generate a new one for each request.");
            Prune(now);
            return match;
        }

        /// <summary>
        /// Check a body against its signed digest.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <param name="contentSha256">Value of the content header.</param>
        /// <exception cref="StorageNodeException">They do not match.</exception>
        public static void VerifyBody(ReadOnlySpan<byte> body, string? contentSha256)
        {
            if (!String.Equals(Convert.ToHexStringLower(SHA256.HashData(body)), contentSha256, StringComparison.Ordinal))
                throw Refused(StorageRequestSigner.ContentHeader + " does not match the body.");
        }

        private static bool Matches(string key, string method, string path, string query, string date, string nonce, string node, string content, string signature)
        {
            string expected = StorageRequestSigner.Sign(key, method, path, query, date, nonce, node, content);
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
        }

        private static string Required(Func<string, string?> header, string name)
        {
            string? value = header(name);
            if (String.IsNullOrEmpty(value)) throw Refused("Header " + name + " is missing. Sign the request as docs/STORAGE_NODE_API.md describes.");
            return value;
        }

        private static bool IsNonce(string nonce)
        {
            if (nonce.Length < 16 || nonce.Length > 128) return false;
            foreach (char c in nonce)
            {
                if (!Char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-') return false;
            }
            return true;
        }

        private static StorageNodeException Refused(string message)
        {
            return new StorageNodeException(StorageNodeErrorEnum.NotAuthorized, message);
        }

        private void Prune(DateTime now)
        {
            long next = Interlocked.Read(ref _NextPruneTicks);
            if (now.Ticks < next || Interlocked.CompareExchange(ref _NextPruneTicks, now.AddSeconds(30).Ticks, next) != next) return;
            foreach (KeyValuePair<string, DateTime> nonce in _Nonces)
            {
                if (nonce.Value < now) _Nonces.TryRemove(nonce.Key, out _);
            }
        }
    }
}
