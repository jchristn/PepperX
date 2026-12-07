namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact replies of the <c>CF.*</c> commands for RESP2 and RESP3.
    /// </summary>
    public static class CuckooReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>CF.RESERVE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Reserve(CuckooReserveRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>CF.ADD</c>/<c>CF.ADDNX</c> (one value; RESP3 boolean), <c>CF.INSERT</c> (array; RESP3 booleans, no space as false), <c>CF.INSERTNX</c> (array of integers, -1 for no space, in both protocols).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(CuckooInsertRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!request.Multi) return SketchReplyHelpers.Single(result, true, protocol);
            return SketchReplyHelpers.Items(result, !request.NotExisting, protocol);
        }

        /// <summary>
        /// <c>CF.EXISTS</c> (one value), <c>CF.MEXISTS</c> (array): RESP3 booleans.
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
        /// <c>CF.COUNT</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(SketchItemsRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Single(result, false, protocol);
        }

        /// <summary>
        /// <c>CF.DEL</c>: integer in RESP2, boolean in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Delete(SketchItemsRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Single(result, true, protocol);
        }

        /// <summary>
        /// <c>CF.COMPACT</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Compact(KeyRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>CF.INFO</c>: a map (flat array in RESP2).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Info(KeyRequest request, SketchInfoResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Info(result);
        }

        /// <summary>
        /// <c>CF.DEBUG</c>: one bulk string.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Debug(KeyRequest request, SketchTextResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Text(result.Lines.Count > 0 ? result.Lines[0] : String.Empty);
        }

        /// <summary>
        /// <c>CF.SCANDUMP</c>: the next position and the chunk, or 0 and nil at the end.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ScanDump(SketchScanDumpRequest request, SketchDumpResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return CommandReply.Arr(CommandReply.Int(result.Iterator), CommandReply.BulkOrNil(result.Data));
        }

        /// <summary>
        /// <c>CF.LOADCHUNK</c>: <c>+OK</c>.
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
