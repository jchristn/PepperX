namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact replies of the <c>CMS.*</c> commands for RESP2 and RESP3.
    /// </summary>
    public static class CountMinReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>CMS.INITBYDIM</c>, <c>CMS.INITBYPROB</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Init(CountMinInitRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>CMS.INCRBY</c>: an array of integers and error items.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply IncrementBy(CountMinIncrementRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Items(result, false, protocol);
        }

        /// <summary>
        /// <c>CMS.QUERY</c>: an array of integers.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Query(SketchItemsRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Items(result, false, protocol);
        }

        /// <summary>
        /// <c>CMS.MERGE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Merge(CountMinMergeRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>CMS.INFO</c>: a map (flat array in RESP2).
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
