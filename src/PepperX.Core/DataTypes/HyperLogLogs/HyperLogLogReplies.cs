namespace PepperX.Core.DataTypes.HyperLogLogs
{
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the HyperLogLog commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically.
    /// </summary>
    public static class HyperLogLogReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>PFADD</c>: integer 1 when changed, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(HyperLogLogAddRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>PFCOUNT</c>: integer.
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
        /// <c>PFMERGE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Merge(HyperLogLogMergeRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        #endregion
    }
}
