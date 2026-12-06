namespace PepperX.Core.DataTypes.Rdb
{
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of <c>DUMP</c> and <c>RESTORE</c> from their typed results, for RESP2 and RESP3.
    /// </summary>
    public static class DumpReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>DUMP</c>: the payload as a bulk string, or a null bulk (RESP2) / null (RESP3) for a missing key.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Dump(KeyRequest request, DumpResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Payload);
        }

        /// <summary>
        /// <c>RESTORE</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Restore(RestoreRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        #endregion
    }
}
