namespace PepperX.Core.DataTypes.KeySpace
{
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the key and expiry commands from their typed results, for RESP2 and
    /// RESP3. The only place these replies are formatted, so both engines reply identically.
    /// </summary>
    public static class KeyReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>DEL</c>, <c>UNLINK</c>, <c>EXISTS</c>, <c>TOUCH</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(KeysRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>TYPE</c>: the type name as a simple string (<c>none</c> for a missing key).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Type(KeyRequest request, KeyTypeResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Simple(result.Exists ? result.TypeName : "none");
        }

        /// <summary>
        /// <c>KEYS</c>: an array of key names.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply List(KeyPatternRequest request, KeyListResult result, ReplyProtocolEnum protocol)
        {
            return KeyArray(result.Keys);
        }

        /// <summary>
        /// <c>SCAN</c>: <c>[cursor, [keys]]</c>, the cursor as a bulk string.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Scan(KeyScanRequest request, KeyScanResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Arr(CommandReply.Bulk(result.NextCursor.ToString(CultureInfo.InvariantCulture)), KeyArray(result.Keys));
        }

        /// <summary>
        /// <c>RENAME</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Rename(KeyRenameRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>RENAMENX</c>: integer 1 when renamed, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RenameIfMissing(KeyRenameRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>COPY</c>: integer 1 when copied, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Copy(KeyCopyRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>MOVE</c>: integer 1 when moved, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Move(KeyMoveRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>RANDOMKEY</c>: a key name, or null when the database is empty.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Random(EmptyRequest request, KeyRandomResult result, ReplyProtocolEnum protocol)
        {
            return result.Key == null ? CommandReply.Nil : CommandReply.Bulk(result.Key);
        }

        /// <summary>
        /// <c>DBSIZE</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply DatabaseSize(EmptyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>FLUSHDB</c>, <c>FLUSHALL</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Flush(KeyFlushRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>OBJECT ENCODING</c>: the encoding as a bulk string; <c>OBJECT FREQ</c>, <c>IDLETIME</c>,
        /// <c>REFCOUNT</c>: integer; null for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Object(KeyObjectRequest request, KeyObjectResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Exists) return CommandReply.Nil;
            if (request.Kind == ObjectInfoKindEnum.Encoding) return CommandReply.Bulk(result.Encoding ?? "raw");
            return CommandReply.Int(result.Value);
        }

        /// <summary>
        /// <c>MEMORY USAGE</c>: bytes, or null for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MemoryUsage(KeyMemoryUsageRequest request, KeyMemoryUsageResult result, ReplyProtocolEnum protocol)
        {
            return result.Bytes.HasValue ? CommandReply.Int(result.Bytes.Value) : CommandReply.Nil;
        }

        /// <summary>
        /// <c>EXPIRE</c>, <c>PEXPIRE</c>, <c>EXPIREAT</c>, <c>PEXPIREAT</c>: integer 1 when applied, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Expire(KeyExpireRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>PERSIST</c>: integer 1 when an expiry was removed, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Persist(KeyRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>TTL</c>: seconds left, rounded to the nearest second; -1 without an expiry, -2 for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply TimeToLive(KeyRequest request, KeyExpiryResult result, ReplyProtocolEnum protocol)
        {
            return Expiry(result, false, false);
        }

        /// <summary>
        /// <c>PTTL</c>: milliseconds left; -1 without an expiry, -2 for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply TimeToLiveMilliseconds(KeyRequest request, KeyExpiryResult result, ReplyProtocolEnum protocol)
        {
            return Expiry(result, false, true);
        }

        /// <summary>
        /// <c>EXPIRETIME</c>: the absolute expiry in Unix seconds, rounded; -1 without an expiry, -2 for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ExpireTime(KeyRequest request, KeyExpiryResult result, ReplyProtocolEnum protocol)
        {
            return Expiry(result, true, false);
        }

        /// <summary>
        /// <c>PEXPIRETIME</c>: the absolute expiry in Unix milliseconds; -1 without an expiry, -2 for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ExpireTimeMilliseconds(KeyRequest request, KeyExpiryResult result, ReplyProtocolEnum protocol)
        {
            return Expiry(result, true, true);
        }

        /// <summary>
        /// <c>SORT</c>, <c>SORT_RO</c>: the sorted values (null where a <c>GET</c> pattern matched nothing), or with
        /// <c>STORE</c> the number of elements stored.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Sort(KeySortRequest request, KeySortResult result, ReplyProtocolEnum protocol)
        {
            if (request.Destination != null) return CommandReply.Int(result.StoredCount);
            // With many GET patterns the same few values can be there millions of times.
            return CommandReply.Arr(new CommandReplyList<byte[]?>(result.Values, 1, static (value, i) => CommandReply.BulkOrNil(value)));
        }

        #endregion

        #region Private-Methods

        private static CommandReply KeyArray(List<string> keys)
        {
            List<CommandReply> items = new List<CommandReply>(keys.Count);
            foreach (string k in keys) items.Add(CommandReply.Bulk(k));
            return CommandReply.Arr(items);
        }

        // Redis ttlGenericCommand: a negative remainder reports 0; seconds round half up.
        private static CommandReply Expiry(KeyExpiryResult result, bool absolute, bool milliseconds)
        {
            if (!result.Exists) return CommandReply.Int(-2);
            if (!result.ExpiresUnixMs.HasValue) return CommandReply.Int(-1);
            long ttl = absolute ? result.ExpiresUnixMs.Value : result.ExpiresUnixMs.Value - result.NowUnixMs;
            if (ttl < 0) ttl = 0;
            return CommandReply.Int(milliseconds ? ttl : (ttl + 500) / 1000);
        }

        #endregion
    }
}
