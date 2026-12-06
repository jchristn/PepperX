namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact replies of the <c>TOPK.*</c> commands for RESP2 and RESP3 (items are sent as C strings, so
    /// they end at their first NUL byte, as in Redis).
    /// </summary>
    public static class TopKReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>TOPK.RESERVE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Reserve(TopKReserveRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>TOPK.ADD</c>, <c>TOPK.INCRBY</c>: per item the expelled item or nil, then the error item where <c>INCRBY</c> stopped.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(TopKAddRequest request, TopKItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            List<CommandReply> items = new List<CommandReply>();
            foreach (byte[]? e in result.Expelled) items.Add(e == null ? CommandReply.Nil : SketchReplyHelpers.CString(e));
            if (result.Error != null) items.Add(CommandReply.Error(result.Error));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>TOPK.QUERY</c>: integers in RESP2, booleans in RESP3.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Query(SketchItemsRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Items(result, true, protocol);
        }

        /// <summary>
        /// <c>TOPK.COUNT</c>: integers.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(SketchItemsRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Items(result, false, protocol);
        }

        /// <summary>
        /// <c>TOPK.LIST</c>: items, each followed by its count with <c>WITHCOUNT</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply List(TopKListRequest request, TopKListResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            List<CommandReply> items = new List<CommandReply>();
            foreach (TopKEntry e in result.Entries)
            {
                items.Add(SketchReplyHelpers.CString(e.Item));
                if (request.WithCount) items.Add(CommandReply.Int(e.Count));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>TOPK.INFO</c>: a map (flat array in RESP2) with decay as a double.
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

        #endregion
    }
}
