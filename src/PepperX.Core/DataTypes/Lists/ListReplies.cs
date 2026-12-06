namespace PepperX.Core.DataTypes.Lists
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the list commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically. Every reply a blocking
    /// command sends when nothing was served is null, so <see cref="DataTypeCommand.IsBlockingMiss"/> holds.
    /// </summary>
    public static class ListReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>LPUSH</c>, <c>RPUSH</c>, <c>LPUSHX</c>, <c>RPUSHX</c>: integer, the length after the push (0 when
        /// an X form found no list).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Push(ListPushRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>LPOP</c>, <c>RPOP</c>: without a count, the element or a null bulk string; with a count, an array,
        /// or a null array when the key does not exist.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Pop(ListPopRequest request, ListElementsResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue)
            {
                return result.Exists && result.Elements.Count > 0 ? CommandReply.Bulk(result.Elements[0]) : CommandReply.Nil;
            }
            if (!result.Exists) return CommandReply.NilArray;
            return Elements(result.Elements);
        }

        /// <summary>
        /// <c>LLEN</c>: integer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Length(KeyRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>LRANGE</c>: an array (empty when the key does not exist).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Range(ListRangeRequest request, ListElementsResult result, ReplyProtocolEnum protocol)
        {
            return Elements(result.Elements);
        }

        /// <summary>
        /// <c>LINDEX</c>: the element or a null bulk string.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Index(ListIndexRequest request, ListElementResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Element);
        }

        /// <summary>
        /// <c>LSET</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Set(ListSetRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>LINSERT</c>: integer, the length after the insert, -1 when the pivot was not found, 0 when the key
        /// does not exist.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Insert(ListInsertRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>LREM</c>: integer, the number removed.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Remove(ListRemoveRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>LTRIM</c>: <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Trim(ListTrimRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// <c>LPOS</c>: without <c>COUNT</c>, the first position or a null bulk string; with <c>COUNT</c>, an
        /// array of positions.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Position(ListPositionRequest request, ListPositionResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue) return result.Positions.Count > 0 ? CommandReply.Int(result.Positions[0]) : CommandReply.Nil;
            List<CommandReply> items = new List<CommandReply>(result.Positions.Count);
            foreach (long p in result.Positions) items.Add(CommandReply.Int(p));
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>LMOVE</c>, <c>RPOPLPUSH</c>, <c>BLMOVE</c>, <c>BRPOPLPUSH</c>: the element moved or a null bulk
        /// string.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Move(ListMoveRequest request, ListElementResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.BulkOrNil(result.Element);
        }

        /// <summary>
        /// <c>LMOVEM</c>, <c>BLMOVEM</c>: an array of the elements moved (even for one), or a null array when the
        /// source does not exist or <c>EXACTLY</c> could not be met.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MoveMany(ListMoveManyRequest request, ListElementsResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Exists) return CommandReply.NilArray;
            return Elements(result.Elements);
        }

        /// <summary>
        /// <c>LMPOP</c>, <c>BLMPOP</c>: [key, [elements]], or a null array when every list was empty.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiPop(ListMultiPopRequest request, ListMultiPopResult result, ReplyProtocolEnum protocol)
        {
            if (result.Key == null) return CommandReply.NilArray;
            return CommandReply.Arr(CommandReply.Bulk(result.Key), Elements(result.Elements));
        }

        /// <summary>
        /// <c>BLPOP</c>, <c>BRPOP</c>: [key, element], or a null array when every list was empty.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply BlockingPop(ListMultiPopRequest request, ListMultiPopResult result, ReplyProtocolEnum protocol)
        {
            if (result.Key == null || result.Elements.Count == 0) return CommandReply.NilArray;
            return CommandReply.Arr(CommandReply.Bulk(result.Key), CommandReply.Bulk(result.Elements[0]));
        }

        #endregion

        #region Private-Methods

        private static CommandReply Elements(List<byte[]> elements)
        {
            List<CommandReply> items = new List<CommandReply>(elements.Count);
            foreach (byte[] e in elements) items.Add(CommandReply.Bulk(e));
            return CommandReply.Arr(items);
        }

        #endregion
    }
}
