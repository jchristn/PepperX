namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact replies of the <c>BF.*</c> commands for RESP2 and RESP3 (booleans in RESP3 where RedisBloom
    /// uses them, maps for <c>BF.INFO</c>).
    /// </summary>
    public static class BloomReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>BF.RESERVE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Reserve(BloomReserveRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>BF.ADD</c> (one value or error), <c>BF.MADD</c>/<c>BF.INSERT</c> (array): integers in RESP2, booleans in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(BloomInsertRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            return request.Multi ? SketchReplyHelpers.Items(result, true, protocol) : SketchReplyHelpers.Single(result, true, protocol);
        }

        /// <summary>
        /// <c>BF.EXISTS</c> (one value), <c>BF.MEXISTS</c> (array): integers in RESP2, booleans in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Exists(SketchItemsRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            return request.Multi ? SketchReplyHelpers.Items(result, true, protocol) : SketchReplyHelpers.Single(result, true, protocol);
        }

        /// <summary>
        /// <c>BF.CARD</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Card(KeyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>BF.INFO</c>: a map (flat array in RESP2); with a field, a one-element array in RESP2 and a one-pair map in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Info(BloomInfoRequest request, SketchInfoResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return result.SingleField ? SketchReplyHelpers.InfoSingle(result, protocol) : SketchReplyHelpers.Info(result);
        }

        /// <summary>
        /// <c>BF.DEBUG</c>: an array of bulk strings.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Debug(KeyRequest request, SketchTextResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            List<CommandReply> lines = new List<CommandReply>();
            foreach (string s in result.Lines) lines.Add(SketchReplyHelpers.Text(s));
            return CommandReply.Arr(lines);
        }

        /// <summary>
        /// <c>BF.SCANDUMP</c>: the next iterator and the chunk (an empty string at the end).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ScanDump(SketchScanDumpRequest request, SketchDumpResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return CommandReply.Arr(CommandReply.Int(result.Iterator), CommandReply.Bulk(result.Data ?? Array.Empty<byte>()));
        }

        /// <summary>
        /// <c>BF.LOADCHUNK</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply LoadChunk(SketchLoadChunkRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        #endregion
    }
}
