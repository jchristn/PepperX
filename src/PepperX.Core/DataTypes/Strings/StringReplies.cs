namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the string commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically.
    /// </summary>
    public static class StringReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>GET</c>, <c>GETDEL</c>: the value, or null.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Value(KeyRequest request, StringValueResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Value);
        }

        /// <summary>
        /// <c>GETEX</c>: the value, or null.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply GetEx(StringGetExRequest request, StringValueResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Value);
        }

        /// <summary>
        /// <c>SET</c>, <c>SETEX</c>, <c>PSETEX</c>, <c>GETSET</c>: with <c>GET</c> the old value or null; otherwise
        /// <c>+OK</c> when written and null when a condition stopped the write.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Set(StringSetRequest request, StringSetResult result, ReplyProtocolEnum protocol)
        {
            if (request.ReturnOldValue) return CommandReply.BulkOrNil(result.OldValue);
            return result.Written ? CommandReply.Ok : CommandReply.Nil;
        }

        /// <summary>
        /// <c>SETNX</c>: integer 1 when written, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SetIfNotExists(StringSetRequest request, StringSetResult result, ReplyProtocolEnum protocol)
        {
            return result.Written ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>MGET</c>: an array of values and nulls.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiGet(KeysRequest request, StringMultiGetResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Values.Count);
            foreach (byte[]? v in result.Values) items.Add(CommandReply.BulkOrNil(v));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>MSET</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiSet(StringMultiSetRequest request, StringMultiSetResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>MSETNX</c>, <c>MSETEX</c>: integer 1 when written, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiSetConditional(StringMultiSetRequest request, StringMultiSetResult result, ReplyProtocolEnum protocol)
        {
            return result.Written ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>STRLEN</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(KeyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>APPEND</c>: the new length.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Append(StringAppendRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>GETRANGE</c>, <c>SUBSTR</c>: the substring (empty for a missing key or an empty range).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Range(StringGetRangeRequest request, StringValueResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Bulk(result.Value ?? Array.Empty<byte>());
        }

        /// <summary>
        /// <c>SETRANGE</c>: the new length.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SetRange(StringSetRangeRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>INCR</c>, <c>DECR</c>, <c>INCRBY</c>, <c>DECRBY</c>: the new value.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Increment(StringIncrementRequest request, StringIncrementResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Value);
        }

        /// <summary>
        /// <c>INCRBYFLOAT</c>: the new value as a bulk string, in both protocols.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply IncrementFloat(StringIncrementFloatRequest request, StringIncrementFloatResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Bulk(result.Text);
        }

        /// <summary>
        /// <c>INCREX</c>: <c>[value, applied]</c>, integers with <c>BYINT</c>; with <c>BYFLOAT</c> bulk strings in
        /// RESP2 and doubles in RESP3 (Redis's human long-double replies).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply IncrementEx(StringIncrementExRequest request, StringIncrementExResult result, ReplyProtocolEnum protocol)
        {
            if (request.IsFloat) return CommandReply.Arr(FloatText(result.FloatValueText, protocol), FloatText(result.FloatAppliedText, protocol));
            return CommandReply.Arr(CommandReply.Int(result.IntegerValue), CommandReply.Int(result.IntegerApplied));
        }

        /// <summary>
        /// <c>LCS</c>: the sequence as a bulk string; with <c>LEN</c> its length; with <c>IDX</c> a map of
        /// <c>matches</c> (each <c>[[a-start, a-end], [b-start, b-end]]</c>, plus the length with
        /// <c>WITHMATCHLEN</c>) and <c>len</c> (a flat array in RESP2).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Lcs(StringLcsRequest request, StringLcsResult result, ReplyProtocolEnum protocol)
        {
            if (request.Mode == LcsModeEnum.Sequence) return CommandReply.Bulk(result.Sequence);
            if (request.Mode == LcsModeEnum.Length) return CommandReply.Int(result.Length);
            List<CommandReply> matches = new List<CommandReply>(result.Matches.Count);
            foreach (StringLcsMatch m in result.Matches)
            {
                List<CommandReply> item = new List<CommandReply>(3);
                item.Add(CommandReply.Arr(CommandReply.Int(m.FirstStart), CommandReply.Int(m.FirstEnd)));
                item.Add(CommandReply.Arr(CommandReply.Int(m.SecondStart), CommandReply.Int(m.SecondEnd)));
                if (request.WithMatchLength) item.Add(CommandReply.Int(m.Length));
                matches.Add(CommandReply.Arr(item));
            }
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>(2);
            entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("matches"), CommandReply.Arr(matches)));
            entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk("len"), CommandReply.Int(result.Length)));
            return CommandReply.MapOf(entries);
        }

        /// <summary>
        /// <c>DELEX</c>: integer 1 when deleted, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply DeleteIf(StringDeleteIfRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>DIGEST</c>: the 16 hex digits as a bulk string, or null for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Digest(KeyRequest request, StringDigestResult result, ReplyProtocolEnum protocol)
        {
            return result.Digest == null ? CommandReply.Nil : CommandReply.Bulk(result.Digest);
        }

        #endregion

        #region Private-Methods

        private static CommandReply FloatText(byte[] text, ReplyProtocolEnum protocol)
        {
            double value;
            if (protocol == ReplyProtocolEnum.Resp3 && RedisDouble.TryParseLoose(text, out value)) return CommandReply.Dbl(value);
            return CommandReply.Bulk(text);
        }

        #endregion
    }
}
