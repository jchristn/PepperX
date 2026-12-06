namespace PepperX.Core.DataTypes.Bits
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the bitmap and bitfield commands from their typed results, for RESP2 and
    /// RESP3. The only place these replies are formatted, so both engines reply identically.
    /// </summary>
    public static class BitReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>SETBIT</c>: the previous bit.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SetBit(BitSetRequest request, BitValueResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Bit);
        }

        /// <summary>
        /// <c>GETBIT</c>: the bit.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply GetBit(BitGetRequest request, BitValueResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Bit);
        }

        /// <summary>
        /// <c>BITCOUNT</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(BitCountRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>BITPOS</c>: the position, or -1.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Position(BitPositionRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>BITOP</c>: the destination's length.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Operation(BitOperationRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>BITFIELD</c>, <c>BITFIELD_RO</c>: one integer per <c>GET</c>, <c>SET</c>, or <c>INCRBY</c>, null where
        /// <c>OVERFLOW FAIL</c> stopped an operation.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Field(BitFieldRequest request, BitFieldResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Values.Count);
            foreach (long? v in result.Values) items.Add(v.HasValue ? CommandReply.Int(v.Value) : CommandReply.Nil);
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>BITRANGEINTARRAY</c>: an array of bit offsets.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RangeIntArray(BitRangeIntArrayRequest request, BitOffsetsResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Offsets.Count);
            foreach (long o in result.Offsets) items.Add(CommandReply.Int(o));
            return CommandReply.Arr(items);
        }

        #endregion
    }
}
