namespace PepperX.Core.DataTypes.Sets
{
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the set commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically.
    /// </summary>
    public static class SetReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>SADD</c>, <c>SREM</c>: integer, the number of members added or removed.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(SetMembersRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>SMEMBERS</c>: a set in RESP3, an array in RESP2. An intset's members come in value order, as in Redis.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Members(KeyRequest request, SetMembersResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.SetOf(Items(SetEncodingRules.IntsetOrder(result.Members)));
        }

        /// <summary>
        /// <c>SISMEMBER</c>: integer 1 or 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply IsMember(SetMembersRequest request, SetContainsResult result, ReplyProtocolEnum protocol)
        {
            return result.Flags.Count > 0 && result.Flags[0] ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>SMISMEMBER</c>: an array of integers 1 or 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply IsMembers(SetMembersRequest request, SetContainsResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Flags.Count);
            foreach (bool f in result.Flags) items.Add(f ? CommandReply.One : CommandReply.Zero);
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>SCARD</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Cardinality(KeyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>SPOP</c>: without a count, the member or a null bulk string; with a count, a set in RESP3 and an
        /// array in RESP2 (empty when the key does not exist).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Pop(SetPopRequest request, SetMembersResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue) return result.Members.Count > 0 ? CommandReply.Bulk(result.Members[0]) : CommandReply.Nil;
            return CommandReply.SetOf(Items(result.Members));
        }

        /// <summary>
        /// <c>SRANDMEMBER</c>: without a count, the member or a null bulk string; with a count, an array in both
        /// protocols (a negative count may repeat members).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RandomMember(SetRandomMemberRequest request, SetMembersResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue) return result.Members.Count > 0 ? CommandReply.Bulk(result.Members[0]) : CommandReply.Nil;
            return CommandReply.Arr(Items(result.Members));
        }

        /// <summary>
        /// <c>SMOVE</c>: integer 1 when moved, else 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Move(SetMoveRequest request, BooleanResult result, ReplyProtocolEnum protocol)
        {
            return result.Value ? CommandReply.One : CommandReply.Zero;
        }

        /// <summary>
        /// <c>SINTER</c>, <c>SUNION</c>, <c>SDIFF</c>: a set in RESP3, an array in RESP2.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Combine(SetCombineRequest request, SetMembersResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.SetOf(Items(SetEncodingRules.IntsetOrder(result.Members)));
        }

        /// <summary>
        /// <c>SINTERSTORE</c>, <c>SUNIONSTORE</c>, <c>SDIFFSTORE</c>: integer, the size of the stored set.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply CombineStore(SetCombineStoreRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>SINTERCARD</c>, <c>SUNIONCARD</c>, <c>SDIFFCARD</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply CombineCardinality(SetCombineCardinalityRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>SSCAN</c>: [cursor as a bulk string, array of members] in both protocols.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Scan(MemberScanRequest request, SetScanResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Arr(CommandReply.Bulk(result.NextCursor.ToString(CultureInfo.InvariantCulture)), CommandReply.Arr(Items(SetEncodingRules.IntsetOrder(result.Members))));
        }

        #endregion

        #region Private-Methods

        private static List<CommandReply> Items(List<byte[]> members)
        {
            List<CommandReply> items = new List<CommandReply>(members.Count);
            foreach (byte[] m in members) items.Add(CommandReply.Bulk(m));
            return items;
        }

        #endregion
    }
}
