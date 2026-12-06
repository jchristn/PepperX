namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact replies of the <c>TDIGEST.*</c> commands for RESP2 and RESP3 (doubles are bulk strings in RESP2).
    /// </summary>
    public static class TDigestReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>TDIGEST.CREATE</c>, <c>TDIGEST.RESET</c>, <c>TDIGEST.ADD</c>, <c>TDIGEST.MERGE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Ok(DataTypeRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>TDIGEST.MIN</c>, <c>TDIGEST.MAX</c>, <c>TDIGEST.TRIMMED_MEAN</c>: one double.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Scalar(DataTypeRequest request, SketchDoublesResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return CommandReply.Dbl(result.Values.Count > 0 ? result.Values[0] : Double.NaN);
        }

        /// <summary>
        /// <c>TDIGEST.QUANTILE</c>, <c>TDIGEST.CDF</c>, <c>TDIGEST.BYRANK</c>, <c>TDIGEST.BYREVRANK</c>: an array of doubles.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Doubles(DataTypeRequest request, SketchDoublesResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Doubles(result);
        }

        /// <summary>
        /// <c>TDIGEST.RANK</c>, <c>TDIGEST.REVRANK</c>: an array of integers.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Ranks(TDigestValuesRequest request, SketchItemsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return SketchReplyHelpers.Items(result, false, protocol);
        }

        /// <summary>
        /// <c>TDIGEST.INFO</c>: a map (flat array in RESP2).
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
