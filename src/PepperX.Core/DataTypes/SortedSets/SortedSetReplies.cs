namespace PepperX.Core.DataTypes.SortedSets
{
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Builds the exact Redis replies of the sorted-set commands from their typed results, for RESP2 and RESP3.
    /// The only place these replies are formatted, so both engines reply identically. Scores are doubles (bulk
    /// strings in RESP2); member-score lists are flat in RESP2 and pairs in RESP3, except where Redis nests in
    /// both (<c>ZMPOP</c>, <c>ZMOVE</c>).
    /// </summary>
    public static class SortedSetReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>ZADD</c> and <c>ZINCRBY</c>: the count of added (or changed) members, or with <c>INCR</c> the new
        /// score, nil when a condition blocked the update.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Add(SortedSetAddRequest request, SortedSetAddResult result, ReplyProtocolEnum protocol)
        {
            if (request.Increment) return result.Score.HasValue ? CommandReply.Dbl(result.Score.Value) : CommandReply.Nil;
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// Integer replies (<c>ZREM</c>, <c>ZCARD</c>, <c>ZCOUNT</c>, <c>ZLEXCOUNT</c>, <c>ZRANGESTORE</c>,
        /// <c>ZREMRANGEBY*</c>, the <c>*STORE</c> forms, <c>ZINTERCARD</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(DataTypeRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>ZSCORE</c>: the score, or nil.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Score(SortedSetMembersRequest request, SortedSetScoresResult result, ReplyProtocolEnum protocol)
        {
            if (result.Scores.Count == 0 || !result.Scores[0].HasValue) return CommandReply.Nil;
            return CommandReply.Dbl(result.Scores[0]!.Value);
        }

        /// <summary>
        /// <c>ZMSCORE</c>: one score or nil per member.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiScore(SortedSetMembersRequest request, SortedSetScoresResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Scores.Count);
            foreach (double? s in result.Scores) items.Add(s.HasValue ? CommandReply.Dbl(s.Value) : CommandReply.Nil);
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>ZRANK</c> and <c>ZREVRANK</c>: the rank, or <c>[rank, score]</c> with <c>WITHSCORE</c>; nil (a nil
        /// array with <c>WITHSCORE</c>) for a missing member.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Rank(SortedSetRankRequest request, SortedSetRankResult result, ReplyProtocolEnum protocol)
        {
            if (!result.Found) return request.WithScore ? CommandReply.NilArray : CommandReply.Nil;
            if (!request.WithScore) return CommandReply.Int(result.Rank);
            return CommandReply.Arr(CommandReply.Int(result.Rank), CommandReply.Dbl(result.Score));
        }

        /// <summary>
        /// <c>ZRANGE</c> and the legacy range commands: members, with scores when asked.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Range(SortedSetRangeRequest request, SortedSetEntriesResult result, ReplyProtocolEnum protocol)
        {
            return Entries(result.Entries, request.WithScores, protocol);
        }

        /// <summary>
        /// <c>ZUNION</c>, <c>ZINTER</c>, <c>ZDIFF</c>: members, with scores when asked.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Combine(SortedSetCombineRequest request, SortedSetEntriesResult result, ReplyProtocolEnum protocol)
        {
            return Entries(result.Entries, request.WithScores, protocol);
        }

        /// <summary>
        /// <c>ZPOPMIN</c> and <c>ZPOPMAX</c>: member-score list; without a count, RESP3 sends one flat pair.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Pop(SortedSetPopRequest request, SortedSetEntriesResult result, ReplyProtocolEnum protocol)
        {
            if (protocol == ReplyProtocolEnum.Resp3 && !request.Count.HasValue && result.Entries.Count > 0)
            {
                SortedSetEntry e = result.Entries[0];
                return CommandReply.Arr(CommandReply.Bulk(e.Member), CommandReply.Dbl(e.Score));
            }
            return Entries(result.Entries, true, protocol);
        }

        /// <summary>
        /// <c>BZPOPMIN</c> and <c>BZPOPMAX</c>: <c>[key, member, score]</c>, or a nil array when nothing was
        /// popped (the timeout reply).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply BlockingPop(SortedSetMultiPopRequest request, SortedSetMultiPopResult result, ReplyProtocolEnum protocol)
        {
            if (result.Key == null || result.Entries.Count == 0) return CommandReply.NilArray;
            SortedSetEntry e = result.Entries[0];
            return CommandReply.Arr(CommandReply.Bulk(result.Key), CommandReply.Bulk(e.Member), CommandReply.Dbl(e.Score));
        }

        /// <summary>
        /// <c>ZMPOP</c> and <c>BZMPOP</c>: <c>[key, [[member, score], ...]]</c> in both protocols, or a nil array.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiPop(SortedSetMultiPopRequest request, SortedSetMultiPopResult result, ReplyProtocolEnum protocol)
        {
            if (result.Key == null) return CommandReply.NilArray;
            return CommandReply.Arr(CommandReply.Bulk(result.Key), Pairs(result.Entries));
        }

        /// <summary>
        /// <c>ZRANDMEMBER</c>: without a count one member or nil; with a count a list, with scores when asked.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply RandomMember(SortedSetRandomMemberRequest request, SortedSetEntriesResult result, ReplyProtocolEnum protocol)
        {
            if (!request.Count.HasValue) return result.Entries.Count == 0 ? CommandReply.Nil : CommandReply.Bulk(result.Entries[0].Member);
            if (result.Draws != null)
            {
                if (!request.WithScores) return CommandReply.Arr(new CommandReplyList<SortedSetEntry>(result.Draws, 1, static (e, i) => CommandReply.Bulk(e.Member)));
                if (protocol == ReplyProtocolEnum.Resp3) return CommandReply.Arr(new CommandReplyList<SortedSetEntry>(result.Draws, 1, static (e, i) => CommandReply.Arr(CommandReply.Bulk(e.Member), CommandReply.Dbl(e.Score))));
                return CommandReply.Arr(new CommandReplyList<SortedSetEntry>(result.Draws, 2, static (e, i) => i == 0 ? CommandReply.Bulk(e.Member) : CommandReply.Dbl(e.Score)));
            }
            return Entries(result.Entries, request.WithScores, protocol);
        }

        /// <summary>
        /// <c>ZSCAN</c>: <c>[cursor, [member, score, ...]]</c>, scores as bulk strings in both protocols.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Scan(MemberScanRequest request, SortedSetScanResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>(result.Entries.Count * 2);
            foreach (SortedSetEntry e in result.Entries)
            {
                items.Add(CommandReply.Bulk(e.Member));
                items.Add(CommandReply.Bulk(RedisDouble.Format(e.Score)));
            }
            return CommandReply.Arr(CommandReply.Bulk(result.NextCursor.ToString(CultureInfo.InvariantCulture)), CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>ZMOVE</c>, <c>BZMOVE</c>, <c>ZMOVEMEMBER</c>: <c>[[member, score], ...]</c> in both protocols, or a nil
        /// array when nothing moved.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Move(DataTypeRequest request, SortedSetEntriesResult result, ReplyProtocolEnum protocol)
        {
            if (result.Entries.Count == 0) return CommandReply.NilArray;
            return Pairs(result.Entries);
        }

        #endregion

        #region Private-Methods

        private static CommandReply Entries(List<SortedSetEntry> entries, bool withScores, ReplyProtocolEnum protocol)
        {
            if (withScores && protocol == ReplyProtocolEnum.Resp3) return Pairs(entries);
            List<CommandReply> items = new List<CommandReply>(withScores ? entries.Count * 2 : entries.Count);
            foreach (SortedSetEntry e in entries)
            {
                items.Add(CommandReply.Bulk(e.Member));
                if (withScores) items.Add(CommandReply.Dbl(e.Score));
            }
            return CommandReply.Arr(items);
        }

        private static CommandReply Pairs(List<SortedSetEntry> entries)
        {
            List<CommandReply> items = new List<CommandReply>(entries.Count);
            foreach (SortedSetEntry e in entries) items.Add(CommandReply.Arr(CommandReply.Bulk(e.Member), CommandReply.Dbl(e.Score)));
            return CommandReply.Arr(items);
        }

        #endregion
    }
}
