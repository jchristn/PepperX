namespace PepperX.Core.DataTypes.Hashes
{
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the hash commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically.
    /// </summary>
    public static class HashReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>HSET</c>: integer, the number of fields added.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Set(HashSetRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>HSETNX</c>: integer 1 when the field was set, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SetNx(HashSetRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return result.Count > 0 ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>HMSET</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiSet(HashSetRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>HGET</c>: the value as a bulk string, or null.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Get(HashFieldsRequest request, HashValuesResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Values.Count > 0 ? result.Values[0] : null);
        }

        /// <summary>
        /// <c>HMGET</c>, <c>HGETDEL</c>: an array with a bulk string or null per field.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Values(HashFieldsRequest request, HashValuesResult result, ReplyProtocolEnum protocol)
        {
            return ValueArray(result.Values);
        }

        /// <summary>
        /// <c>HGETEX</c>: an array with a bulk string or null per field.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply GetEx(HashGetExRequest request, HashValuesResult result, ReplyProtocolEnum protocol)
        {
            return ValueArray(result.Values);
        }

        /// <summary>
        /// <c>HGETALL</c> (a map in RESP3, a flat field-value array in RESP2), <c>HKEYS</c> and <c>HVALS</c>
        /// (arrays), chosen by the request's <see cref="HashGetAllRequest.IncludeFields"/> and
        /// <see cref="HashGetAllRequest.IncludeValues"/>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply GetAll(HashGetAllRequest request, HashEntriesResult result, ReplyProtocolEnum protocol)
        {
            if (request.IncludeFields && request.IncludeValues) return FieldValueMap(result.Entries);
            List<CommandReply> items = new List<CommandReply>(result.Entries.Count);
            foreach (HashFieldEntry e in result.Entries) items.Add(CommandReply.Bulk(request.IncludeFields ? e.Field : e.Value));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>HDEL</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(HashFieldsRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>HEXISTS</c>: integer 1 or 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Exists(HashFieldRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>HLEN</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Length(KeyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>HSTRLEN</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply StringLength(HashFieldRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>HINCRBY</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Increment(HashIncrementRequest request, HashIncrementResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Value);
        }

        /// <summary>
        /// <c>HINCRBYFLOAT</c>: the stored text as a bulk string in both protocols.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply IncrementFloat(HashIncrementFloatRequest request, HashIncrementFloatResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Bulk(result.Text);
        }

        /// <summary>
        /// <c>HRANDFIELD</c>: without a count, a field or null; with a count, an array of fields, or with
        /// <c>WITHVALUES</c> a flat field-value array in RESP2 and an array of [field, value] pairs in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RandomField(HashRandomFieldRequest request, HashEntriesResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue) return result.Entries.Count > 0 ? CommandReply.Bulk(result.Entries[0].Field) : CommandReply.Nil;
            if (result.Draws != null)
            {
                if (!request.WithValues) return CommandReply.Arr(new CommandReplyList<HashFieldEntry>(result.Draws, 1, static (e, i) => CommandReply.Bulk(e.Field)));
                if (protocol == ReplyProtocolEnum.Resp3) return CommandReply.Arr(new CommandReplyList<HashFieldEntry>(result.Draws, 1, static (e, i) => CommandReply.Arr(CommandReply.Bulk(e.Field), CommandReply.Bulk(e.Value))));
                return CommandReply.Arr(new CommandReplyList<HashFieldEntry>(result.Draws, 2, static (e, i) => CommandReply.Bulk(i == 0 ? e.Field : e.Value)));
            }
            List<CommandReply> items = new List<CommandReply>(result.Entries.Count * 2);
            foreach (HashFieldEntry e in result.Entries)
            {
                if (!request.WithValues)
                {
                    items.Add(CommandReply.Bulk(e.Field));
                }
                else if (protocol == ReplyProtocolEnum.Resp3)
                {
                    items.Add(CommandReply.Arr(CommandReply.Bulk(e.Field), CommandReply.Bulk(e.Value)));
                }
                else
                {
                    items.Add(CommandReply.Bulk(e.Field));
                    items.Add(CommandReply.Bulk(e.Value));
                }
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>HSCAN</c>: [cursor as a bulk string, flat field-value array (fields only with <c>NOVALUES</c>)] in
        /// both protocols.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Scan(MemberScanRequest request, HashScanResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Entries.Count * 2);
            foreach (HashFieldEntry e in result.Entries)
            {
                items.Add(CommandReply.Bulk(e.Field));
                if (!request.NoValues) items.Add(CommandReply.Bulk(e.Value));
            }
            return CommandReply.Arr(CommandReply.Bulk(result.NextCursor.ToString(CultureInfo.InvariantCulture)), CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>HSETEX</c>: integer 1 when the fields were set, 0 when the condition failed.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SetEx(HashSetExRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>HEXPIRE</c>, <c>HPEXPIRE</c>, <c>HEXPIREAT</c>, <c>HPEXPIREAT</c>: an array with a code per field
        /// (-2 no such field, 0 condition not met, 1 set, 2 deleted because the time is in the past).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Expire(HashFieldExpireRequest request, HashFieldCodesResult result, ReplyProtocolEnum protocol)
        {
            return CodeArray(result.Codes);
        }

        /// <summary>
        /// <c>HPERSIST</c>: an array with a code per field (-2 no such field, -1 no expiry, 1 removed).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Codes(HashFieldsRequest request, HashFieldCodesResult result, ReplyProtocolEnum protocol)
        {
            return CodeArray(result.Codes);
        }

        /// <summary>
        /// <c>HTTL</c>: an array with the remaining seconds per field, rounded up (-2 no such field, -1 no expiry).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply TimeToLive(HashFieldsRequest request, HashFieldExpiryResult result, ReplyProtocolEnum protocol)
        {
            return ExpiryArray(result, result.NowUnixMs, true);
        }

        /// <summary>
        /// <c>HPTTL</c>: an array with the remaining milliseconds per field (-2 no such field, -1 no expiry).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply TimeToLiveMs(HashFieldsRequest request, HashFieldExpiryResult result, ReplyProtocolEnum protocol)
        {
            return ExpiryArray(result, result.NowUnixMs, false);
        }

        /// <summary>
        /// <c>HEXPIRETIME</c>: an array with the Unix expiry in seconds per field, rounded up as Redis does (-2 no
        /// such field, -1 no expiry).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ExpireTime(HashFieldsRequest request, HashFieldExpiryResult result, ReplyProtocolEnum protocol)
        {
            return ExpiryArray(result, 0, true);
        }

        /// <summary>
        /// <c>HPEXPIRETIME</c>: an array with the Unix expiry in milliseconds per field (-2 no such field, -1 no
        /// expiry).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ExpireTimeMs(HashFieldsRequest request, HashFieldExpiryResult result, ReplyProtocolEnum protocol)
        {
            return ExpiryArray(result, 0, false);
        }

        #endregion

        #region Private-Methods

        private static CommandReply ValueArray(List<byte[]?> values)
        {
            List<CommandReply> items = new List<CommandReply>(values.Count);
            foreach (byte[]? v in values) items.Add(CommandReply.BulkOrNil(v));
            return CommandReply.Arr(items);
        }

        private static CommandReply CodeArray(List<long> codes)
        {
            List<CommandReply> items = new List<CommandReply>(codes.Count);
            foreach (long code in codes) items.Add(CommandReply.Int(code));
            return CommandReply.Arr(items);
        }

        private static CommandReply FieldValueMap(List<HashFieldEntry> entries)
        {
            List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>(entries.Count);
            foreach (HashFieldEntry e in entries) map.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(e.Field), CommandReply.Bulk(e.Value)));
            return CommandReply.MapOf(map);
        }

        private static CommandReply ExpiryArray(HashFieldExpiryResult result, long baseMs, bool seconds)
        {
            List<CommandReply> items = new List<CommandReply>(result.Fields.Count);
            foreach (HashFieldExpiry f in result.Fields)
            {
                if (!f.Exists) items.Add(CommandReply.Int(-2));
                else if (!f.ExpiresUnixMs.HasValue) items.Add(CommandReply.Int(-1));
                else if (f.ExpiresUnixMs.Value < result.NowUnixMs) items.Add(CommandReply.Int(-2));
                else if (seconds) items.Add(CommandReply.Int((f.ExpiresUnixMs.Value + 999 - baseMs) / 1000));
                else items.Add(CommandReply.Int(f.ExpiresUnixMs.Value - baseMs));
            }
            return CommandReply.Arr(items);
        }

        #endregion
    }
}
