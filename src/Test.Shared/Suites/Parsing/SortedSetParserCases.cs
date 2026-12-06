namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-ZST: sorted sets, from <c>ZADD</c> to <c>ZMOVEMEMBER</c>, and the blocking <c>BZPOPMIN</c>,
    /// <c>BZPOPMAX</c>, <c>BZMPOP</c>, <c>BZMOVE</c>.
    /// </summary>
    internal static class SortedSetParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-ZST-01", "ZADD flags, entries, and INCR, and ZINCRBY, build their requests", () =>
            {
                SortedSetAddRequest add = ParserKit.Request<SortedSetAddRequest>("zadd", "k", "nx", "Ch", "1.5", "a", "-inf", "b");
                Check.Equal("k", add.Key, "key");
                Check.True(add.OnlyIfNew && add.ReturnChanged && !add.OnlyIfExists && !add.Increment && !add.OnlyIfGreater && !add.OnlyIfLess, "NX CH flags");
                Check.Equal(2, add.Entries.Count, "entries");
                Check.Equal("a", Text(add.Entries[0].Member), "first member");
                Check.Equal(1.5, add.Entries[0].Score, "first score");
                Check.True(Double.IsNegativeInfinity(add.Entries[1].Score), "-inf score");
                SortedSetAddRequest gt = ParserKit.Request<SortedSetAddRequest>("ZADD", "k", "XX", "GT", "INCR", "2", "m");
                Check.True(gt.OnlyIfExists && gt.OnlyIfGreater && gt.Increment, "XX GT INCR");
                SortedSetAddRequest lt = ParserKit.Request<SortedSetAddRequest>("ZADD", "k", "LT", "1", "m");
                Check.True(lt.OnlyIfLess, "LT");
                SortedSetAddRequest member = ParserKit.Request<SortedSetAddRequest>("ZADD", "k", "1", "NX");
                Check.False(member.OnlyIfNew, "a member named NX after the first score is a member");
                Check.Equal("NX", Text(member.Entries[0].Member), "member NX");
                SortedSetAddRequest incr = ParserKit.Request<SortedSetAddRequest>("ZINCRBY", "k", "-2.5", "m");
                Check.True(incr.Increment, "ZINCRBY is an increment");
                Check.Equal(-2.5, incr.Entries[0].Score, "increment");
                Check.Equal("m", Text(incr.Entries[0].Member), "increment member");
            }));

            cases.Add(ParserKit.Diff("T-PRS-ZST-02", "ZADD and ZINCRBY argument errors match Redis", async r =>
            {
                string k = r.Key("z");
                await SameErrors(r, new string[][]
                {
                    new[] { "ZADD", k, "NX", "XX", "1", "a" },
                    new[] { "ZADD", k, "GT", "LT", "1", "a" },
                    new[] { "ZADD", k, "NX", "GT", "1", "a" },
                    new[] { "ZADD", k, "LT", "NX", "1", "a" },
                    new[] { "ZADD", k, "INCR", "1", "a", "2", "b" },
                    new[] { "ZADD", k, "1", "a", "2" },
                    new[] { "ZADD", k, "NX", "XX", "1" },
                    new[] { "ZADD", k, "NX", "XX", "CH" },
                    new[] { "ZADD", k, "x", "a" },
                    new[] { "ZADD", k, "nan", "a" },
                    new[] { "ZADD", k, "1", "a", "x", "b" },
                    new[] { "ZADD", k, "CH" },
                    new[] { "ZADD", k, "INCR", "x", "a" },
                    new[] { "ZINCRBY", k, "x", "a" },
                    new[] { "ZINCRBY", k, "nan", "a" },
                    new[] { "ZINCRBY", k, "1" }
                });
                await r.SameAccept("ZADD", k, "GT", "CH", "1", "a");
                await r.SameAccept("ZADD", k, "+inf", "b", "-inf", "c");
                await r.SameAccept("ZADD", k, "XX", "XX", "1", "a");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-ZST-03", "ZRANGE and the legacy range commands normalize their queries", () =>
            {
                SortedSetRangeRequest rank = ParserKit.Request<SortedSetRangeRequest>("ZRANGE", "k", "0", "-1", "WITHSCORES");
                Check.Equal(SortedSetRangeKindEnum.Rank, rank.Query.Kind, "rank kind");
                Check.Equal(0L, rank.Query.Start, "start");
                Check.Equal(-1L, rank.Query.Stop, "stop");
                Check.True(rank.WithScores && !rank.Query.Reverse, "withscores, forward");
                Check.Equal(-1L, rank.Query.Count, "no limit");
                SortedSetRangeRequest revScore = ParserKit.Request<SortedSetRangeRequest>("ZRANGE", "k", "(5", "1", "BYSCORE", "REV", "LIMIT", "1", "2");
                Check.Equal(SortedSetRangeKindEnum.Score, revScore.Query.Kind, "score kind");
                Check.True(revScore.Query.Reverse, "reverse");
                Check.Equal(1.0, revScore.Query.MinScore.Value, "REV takes max first: min");
                Check.Equal(5.0, revScore.Query.MaxScore.Value, "REV takes max first: max");
                Check.True(revScore.Query.MaxScore.Exclusive && !revScore.Query.MinScore.Exclusive, "exclusive max");
                Check.Equal(1L, revScore.Query.Offset, "offset");
                Check.Equal(2L, revScore.Query.Count, "count");
                SortedSetRangeRequest legacy = ParserKit.Request<SortedSetRangeRequest>("ZREVRANGEBYSCORE", "k", "+inf", "-inf", "WITHSCORES", "LIMIT", "0", "3");
                Check.True(legacy.Query.Reverse && legacy.WithScores && legacy.Query.Kind == SortedSetRangeKindEnum.Score, "ZREVRANGEBYSCORE");
                Check.True(Double.IsNegativeInfinity(legacy.Query.MinScore.Value) && Double.IsPositiveInfinity(legacy.Query.MaxScore.Value), "legacy REV bounds");
                SortedSetRangeRequest lex = ParserKit.Request<SortedSetRangeRequest>("ZREVRANGEBYLEX", "k", "[c", "(a");
                Check.True(lex.Query.Kind == SortedSetRangeKindEnum.Lex && lex.Query.Reverse, "lex reverse");
                Check.Equal("a", Text(lex.Query.MinLex!.Member), "lex min");
                Check.True(lex.Query.MinLex.Exclusive && !lex.Query.MaxLex!.Exclusive, "lex exclusivity");
                SortedSetRangeRequest revRank = ParserKit.Request<SortedSetRangeRequest>("ZREVRANGE", "k", "1", "3");
                Check.True(revRank.Query.Reverse && revRank.Query.Start == 1 && revRank.Query.Stop == 3, "ZREVRANGE keeps start and stop");
                SortedSetRangeStoreRequest store = ParserKit.Request<SortedSetRangeStoreRequest>("ZRANGESTORE", "d", "s", "-", "+", "BYLEX", "LIMIT", "0", "5");
                Check.Equal("d", store.Destination, "destination");
                Check.Equal("s", store.Source, "source");
                Check.Equal(2, store.GetKeys().Count, "store keys");
                Check.True(store.Query.Kind == SortedSetRangeKindEnum.Lex && store.Query.MinLex!.IsNegativeInfinity && store.Query.MaxLex!.IsPositiveInfinity, "store lex");
                SortedSetRemoveRangeRequest rem = ParserKit.Request<SortedSetRemoveRangeRequest>("ZREMRANGEBYSCORE", "k", "(1", "2");
                Check.True(rem.Query.Kind == SortedSetRangeKindEnum.Score && rem.Query.MinScore.Exclusive, "ZREMRANGEBYSCORE");
                Check.Equal(SortedSetRangeKindEnum.Rank, ParserKit.Request<SortedSetRemoveRangeRequest>("ZREMRANGEBYRANK", "k", "0", "1").Query.Kind, "ZREMRANGEBYRANK");
                Check.Equal(SortedSetRangeKindEnum.Lex, ParserKit.Request<SortedSetRemoveRangeRequest>("ZREMRANGEBYLEX", "k", "-", "+").Query.Kind, "ZREMRANGEBYLEX");
                SortedSetCountRequest count = ParserKit.Request<SortedSetCountRequest>("ZCOUNT", "k", "-inf", "(3");
                Check.True(count.Max.Exclusive && count.Max.Value == 3, "ZCOUNT");
                SortedSetLexCountRequest lexCount = ParserKit.Request<SortedSetLexCountRequest>("ZLEXCOUNT", "k", "[a", "+");
                Check.True(lexCount.Max!.IsPositiveInfinity, "ZLEXCOUNT");
            }));

            cases.Add(ParserKit.Diff("T-PRS-ZST-04", "Range argument errors and illegal combinations match Redis", async r =>
            {
                string k = r.Key("z");
                string d = r.Key("d");
                await SameErrors(r, new string[][]
                {
                    new[] { "ZRANGE", k, "0", "1", "BYSCORE", "BYLEX" },
                    new[] { "ZRANGE", k, "0", "1", "BYSCORE", "BYSCORE" },
                    new[] { "ZRANGE", k, "0", "1", "REV", "REV" },
                    new[] { "ZRANGE", k, "0", "1", "LIMIT", "0", "1" },
                    new[] { "ZRANGE", k, "0", "1", "LIMIT", "x", "1" },
                    new[] { "ZRANGE", k, "a", "b", "BYLEX", "WITHSCORES" },
                    new[] { "ZRANGE", k, "[a", "[b", "BYLEX", "WITHSCORES", "LIMIT", "0", "1" },
                    new[] { "ZRANGE", k, "0", "1", "LIMIT", "0" },
                    new[] { "ZRANGE", k, "x", "1" },
                    new[] { "ZRANGE", k, "0", "1.5" },
                    new[] { "ZRANGE", k, "x", "1", "BYSCORE" },
                    new[] { "ZRANGE", k, "1", "(x", "BYSCORE", "REV" },
                    new[] { "ZRANGE", k, "a", "b", "BYLEX" },
                    new[] { "ZRANGE", k, "0", "1", "FOO" },
                    new[] { "ZRANGESTORE", d, k, "0", "1", "WITHSCORES" },
                    new[] { "ZRANGESTORE", d, k, "0", "1", "LIMIT", "0", "1" },
                    new[] { "ZREVRANGE", k, "0", "1", "BYSCORE" },
                    new[] { "ZREVRANGE", k, "0", "1", "REV" },
                    new[] { "ZREVRANGE", k, "0", "1", "LIMIT", "0", "1" },
                    new[] { "ZRANGEBYSCORE", k, "0", "1", "BYSCORE" },
                    new[] { "ZRANGEBYSCORE", k, "0", "1", "LIMIT", "0", "1", "WITHSCORES", "FOO" },
                    new[] { "ZRANGEBYSCORE", k, "0", "1", "LIMIT", "0" },
                    new[] { "ZRANGEBYSCORE", k, "(1", "[2" },
                    new[] { "ZREVRANGEBYSCORE", k, "x", "1" },
                    new[] { "ZRANGEBYLEX", k, "-", "+", "WITHSCORES" },
                    new[] { "ZRANGEBYLEX", k, "a", "+" },
                    new[] { "ZREVRANGEBYLEX", k, "+", "-x" },
                    new[] { "ZREMRANGEBYRANK", k, "x", "1" },
                    new[] { "ZREMRANGEBYSCORE", k, "x", "1" },
                    new[] { "ZREMRANGEBYLEX", k, "x", "1" },
                    new[] { "ZCOUNT", k, "x", "1" },
                    new[] { "ZCOUNT", k, "1", "(x" },
                    new[] { "ZCOUNT", k, "nan", "1" },
                    new[] { "ZLEXCOUNT", k, "a", "b" },
                    new[] { "ZLEXCOUNT", k, "", "+" }
                });
                await r.SameAccept("ZRANGE", k, "0", "1", "LIMIT", "0", "-1");
                await r.SameAccept("ZRANGE", k, "0", "1", "LIMIT", "5", "-1");
                await r.SameAccept("ZRANGEBYLEX", k, "-", "+", "LIMIT", "0", "1", "LIMIT", "1", "2");
                await r.SameAccept("ZRANGE", k, "1", "2", "BYSCORE", "REV", "LIMIT", "0", "1");
                await r.SameAccept("ZRANGEBYSCORE", k, "1", "2", "WITHSCORES", "WITHSCORES", "LIMIT", "0", "-5");
                await r.SameAccept("ZRANGE", k, "(1", "+inf", "byscore", "withscores", "rev");
                await r.SameAccept("ZRANGESTORE", d, k, "[a", "(b", "BYLEX", "REV");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-ZST-05", "Pops, multi-pops, blocking forms, random members, and moves build their requests", () =>
            {
                SortedSetPopRequest pop = ParserKit.Request<SortedSetPopRequest>("ZPOPMAX", "k");
                Check.True(pop.End == SortedSetEndEnum.Max && !pop.Count.HasValue, "ZPOPMAX without count");
                Check.Equal(0L, ParserKit.Request<SortedSetPopRequest>("ZPOPMIN", "k", "0").Count!.Value, "count 0");
                SortedSetMultiPopRequest mpop = ParserKit.Request<SortedSetMultiPopRequest>("ZMPOP", "2", "a", "b", "max", "count", "3");
                Check.Equal(2, mpop.Keys.Count, "ZMPOP keys");
                Check.True(mpop.End == SortedSetEndEnum.Max && mpop.Count == 3, "ZMPOP max count 3");
                Check.True(ParserKit.Parse("ZMPOP", "1", "a", "MIN").BlockTimeoutSeconds == null, "ZMPOP is not blocking");
                DataTypeCommand bz = ParserKit.Parse("BZPOPMIN", "a", "b", "1.5");
                SortedSetMultiPopRequest bzr = (SortedSetMultiPopRequest)bz.Request;
                Check.Equal(2, bzr.Keys.Count, "BZPOPMIN keys");
                Check.True(bzr.End == SortedSetEndEnum.Min && bzr.Count == 1, "BZPOPMIN pops one minimum");
                Check.Equal(1.5, bz.BlockTimeoutSeconds!.Value, "BZPOPMIN timeout");
                DataTypeCommand bzmpop = ParserKit.Parse("BZMPOP", "0", "1", "a", "MAX", "COUNT", "2");
                Check.Equal(0.0, bzmpop.BlockTimeoutSeconds!.Value, "BZMPOP timeout 0 blocks forever");
                Check.Equal(2L, ((SortedSetMultiPopRequest)bzmpop.Request).Count, "BZMPOP count");
                DataTypeCommand bzmove = ParserKit.Parse("BZMOVE", "s", "d", "MAX", "0.25", "COUNT", "4");
                SortedSetMoveRequest bzm = (SortedSetMoveRequest)bzmove.Request;
                Check.True(bzm.Selection == SortedSetMoveSelectionEnum.Max && bzm.Count == 4, "BZMOVE selection and count");
                Check.Equal(0.25, bzmove.BlockTimeoutSeconds!.Value, "BZMOVE timeout");
                SortedSetMoveRequest move = ParserKit.Request<SortedSetMoveRequest>("ZMOVE", "s", "d", "BYSCORE", "(1", "+inf", "COUNT", "2");
                Check.True(move.Selection == SortedSetMoveSelectionEnum.Score && move.MinScore.Exclusive && Double.IsPositiveInfinity(move.MaxScore.Value) && move.Count == 2, "ZMOVE BYSCORE");
                Check.Equal(2, move.GetKeys().Count, "ZMOVE keys");
                SortedSetMoveMembersRequest mm = ParserKit.Request<SortedSetMoveMembersRequest>("ZMOVEMEMBER", "s", "d", "MEMBERS", "2", "a", "b", "xx");
                Check.True(mm.Condition == MemberPresenceConditionEnum.IfPresent && mm.Members.Count == 2, "ZMOVEMEMBER options after members");
                Check.Equal(MemberPresenceConditionEnum.IfAbsent, ParserKit.Request<SortedSetMoveMembersRequest>("ZMOVEMEMBER", "s", "d", "NX", "MEMBERS", "1", "a").Condition, "NX");
                SortedSetRandomMemberRequest rnd = ParserKit.Request<SortedSetRandomMemberRequest>("ZRANDMEMBER", "k", "-5", "WITHSCORES");
                Check.True(rnd.Count == -5 && rnd.WithScores, "ZRANDMEMBER count and scores");
                Check.False(ParserKit.Request<SortedSetRandomMemberRequest>("ZRANDMEMBER", "k").Count.HasValue, "ZRANDMEMBER single");
                SortedSetRankRequest rank = ParserKit.Request<SortedSetRankRequest>("ZREVRANK", "k", "m", "withscore");
                Check.True(rank.Reverse && rank.WithScore, "ZREVRANK WITHSCORE");
                MemberScanRequest scan = ParserKit.Request<MemberScanRequest>("ZSCAN", "k", "18446744073709551615", "MATCH", "*", "COUNT", "7");
                Check.True(scan.Cursor == UInt64.MaxValue && scan.Pattern == null && scan.Count == 7, "ZSCAN MATCH * is no pattern");
                Check.Equal("a*", Text(ParserKit.Request<MemberScanRequest>("ZSCAN", "k", "0", "MATCH", "a*").Pattern!), "ZSCAN pattern");
                Check.Equal(3, ParserKit.Request<SortedSetMembersRequest>("ZMSCORE", "k", "a", "b", "c").Members.Count, "ZMSCORE members");
            }));

            cases.Add(ParserKit.Diff("T-PRS-ZST-06", "Pop, multi-pop, blocking, random, rank, scan, and move errors match Redis", async r =>
            {
                string k = r.Key("z");
                string d = r.Key("d");
                await r.Run("ZADD", k, "1", "a", "2", "b");
                await SameErrors(r, new string[][]
                {
                    new[] { "ZPOPMIN", k, "x" },
                    new[] { "ZPOPMIN", k, "-1" },
                    new[] { "ZPOPMAX", k, "1", "2" },
                    new[] { "ZMPOP", "0", k, "MIN" },
                    new[] { "ZMPOP", "x", k, "MIN" },
                    new[] { "ZMPOP", "-1", k, "MIN" },
                    new[] { "ZMPOP", "99999999999999999999", k, "MIN" },
                    new[] { "ZMPOP", "2", k, "MIN" },
                    new[] { "ZMPOP", "1", k, "FOO" },
                    new[] { "ZMPOP", "1", k, "MIN", "COUNT", "0" },
                    new[] { "ZMPOP", "1", k, "MIN", "COUNT", "-1" },
                    new[] { "ZMPOP", "1", k, "MIN", "COUNT", "x" },
                    new[] { "ZMPOP", "1", k, "MIN", "COUNT", "1", "COUNT", "2" },
                    new[] { "ZMPOP", "1", k, "MIN", "COUNT" },
                    new[] { "ZMPOP", "1", k, "MIN", "FOO" },
                    new[] { "BZPOPMIN", k, "x" },
                    new[] { "BZPOPMAX", k, "-1" },
                    new[] { "BZPOPMIN", k, "1e30" },
                    new[] { "BZMPOP", "x", "1", k, "MIN" },
                    new[] { "BZMPOP", "0.01", "0", k, "MIN" },
                    new[] { "BZMPOP", "-1", "0", k, "MIN" },
                    new[] { "BZMPOP", "0.01", "1", k, "FOO" },
                    new[] { "BZMPOP", "0.01", "1", k, "MIN", "COUNT", "0" },
                    new[] { "BZMPOP", "x", "1", k, "FOO" },
                    new[] { "BZMPOP", "x", "1", k, "MIN", "COUNT", "0" },
                    new[] { "BZMPOP", "x", "1", k, "MIN", "FOO" },
                    new[] { "BZMOVE", k, d, "MIN", "x", "FOO" },
                    new[] { "BZMOVE", k, d, "MIN", "x", "COUNT", "0" },
                    new[] { "ZRANDMEMBER", k, "x" },
                    new[] { "ZRANDMEMBER", k, "1", "FOO" },
                    new[] { "ZRANDMEMBER", k, "1", "WITHSCORES", "x" },
                    new[] { "ZRANDMEMBER", k, "-9223372036854775808" },
                    new[] { "ZRANDMEMBER", k, "-9223372036854775808", "WITHSCORES" },
                    new[] { "ZRANDMEMBER", k, "-4611686018427387904", "WITHSCORES" },
                    new[] { "ZRANDMEMBER", k, "4611686018427387904", "WITHSCORES" },
                    new[] { "ZRANK", k, "a", "FOO" },
                    new[] { "ZRANK", k, "a", "WITHSCORE", "x" },
                    new[] { "ZREVRANK", k, "a", "WITHSCORES" },
                    new[] { "ZSCAN", k, "x" },
                    new[] { "ZSCAN", k, "-1" },
                    new[] { "ZSCAN", k, "0", "COUNT", "0" },
                    new[] { "ZSCAN", k, "0", "COUNT", "-1" },
                    new[] { "ZSCAN", k, "0", "COUNT", "x" },
                    new[] { "ZSCAN", k, "0", "MATCH" },
                    new[] { "ZSCAN", k, "0", "FOO", "1" },
                    new[] { "ZSCAN", k, "0", "NOSCORES" },
                    new[] { "ZSCAN", k, "0", "NOVALUES" },
                    new[] { "ZSCAN", k, "0", "TYPE", "zset" },
                    new[] { "ZMOVE", k, d, "FOO" },
                    new[] { "ZMOVE", k, d, "MIN", "COUNT", "0" },
                    new[] { "ZMOVE", k, d, "MIN", "COUNT", "x" },
                    new[] { "ZMOVE", k, d, "MIN", "COUNT", "-1" },
                    new[] { "ZMOVE", k, d, "BYSCORE", "x", "1" },
                    new[] { "ZMOVE", k, d, "BYSCORE", "1", "x" },
                    new[] { "ZMOVE", k, d, "BYSCORE", "1" },
                    new[] { "ZMOVE", k, d, "BYSCORE", "x", "1", "FOO" },
                    new[] { "ZMOVE", k, d, "BYSCORE", "1", "2", "COUNT" },
                    new[] { "ZMOVE", k, d, "BYSCORE", "1", "2", "MIN" },
                    new[] { "ZMOVE", k, d, "MIN", "FOO" },
                    new[] { "ZMOVE", k, d, "MIN", "COUNT" },
                    new[] { "ZMOVE", k, d, "MIN", "COUNT", "1", "COUNT", "2" },
                    new[] { "ZMOVE", k, d, "FOO", "1", "2", "3" },
                    new[] { "BZMOVE", k, d, "MIN", "x" },
                    new[] { "BZMOVE", k, d, "MIN", "-1" },
                    new[] { "BZMOVE", k, d, "FOO", "0.01" },
                    new[] { "BZMOVE", k, d, "FOO", "x" },
                    new[] { "BZMOVE", k, d, "MIN", "COUNT", "2", "0.01" },
                    new[] { "BZMOVE", k, d, "BYSCORE", "0", "1", "0.01" },
                    new[] { "BZMOVE", k, d, "MIN", "0.01", "COUNT", "0" },
                    new[] { "BZMOVE", k, d, "MIN", "0.01", "FOO" },
                    new[] { "BZMOVE", k, d, "MIN", "0.01", "COUNT", "1", "COUNT", "2" },
                    new[] { "BZMOVE", k, d, "MAX", "0", "COUNT" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "2", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "3", "a", "b" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "0", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "x", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "-1", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "99999999999999999999", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "XX", "MEMBERS", "1", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "XX", "NX", "MEMBERS", "1", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "XX", "MEMBERS", "x", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "XX", "MEMBERS", "2", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "NX", "MEMBERS", "1", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "1", "a", "XX", "XX" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "NX", "NX" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "XX", "MEMBERS" },
                    new[] { "ZMOVEMEMBER", k, d, "NX", "MEMBERS", "1" },
                    new[] { "ZMOVEMEMBER", k, d, "FOO", "1", "a" },
                    new[] { "ZMOVEMEMBER", k, d, "a", "b", "c" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "1", "a", "b" },
                    new[] { "ZMOVEMEMBER", k, d, "MEMBERS", "1", "a", "MEMBERS", "1", "b" }
                });
                await r.SameAccept("ZPOPMIN", k, "0");
                await r.SameAccept("ZMOVEMEMBER", d, k, "members", "1", "q", "nx");
                await r.SameAccept("ZRANDMEMBER", r.Key("none"), "-9223372036854775807");
                await r.SameAccept("ZRANDMEMBER", r.Key("none"), "-4611686018427387903", "WITHSCORES");
                await r.SameAccept("ZSCAN", k, "0", "MATCH", "*", "COUNT", "1", "MATCH", "a*");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-ZST-07", "ZUNION, ZINTER, ZDIFF, their STORE forms, and ZINTERCARD build their requests", () =>
            {
                SortedSetCombineRequest union = ParserKit.Request<SortedSetCombineRequest>("ZUNION", "2", "a", "b", "WEIGHTS", "2", "0.5", "AGGREGATE", "count", "WITHSCORES");
                Check.Equal(SetOperationEnum.Union, union.Operation, "union");
                Check.Equal(2, union.Keys.Count, "keys");
                Check.Equal(2, union.Weights.Count, "weights");
                Check.Equal(0.5, union.Weights[1], "second weight");
                Check.Equal(SortedSetAggregateEnum.Count, union.Aggregate, "AGGREGATE COUNT");
                Check.True(union.WithScores, "withscores");
                SortedSetCombineRequest inter = ParserKit.Request<SortedSetCombineRequest>("ZINTER", "1", "a", "AGGREGATE", "MIN", "AGGREGATE", "MAX", "WEIGHTS", "1", "WEIGHTS", "3");
                Check.True(inter.Operation == SetOperationEnum.Intersect && inter.Aggregate == SortedSetAggregateEnum.Max, "last aggregate wins");
                Check.True(inter.Weights.Count == 1 && inter.Weights[0] == 3, "last weights win");
                SortedSetCombineRequest diff = ParserKit.Request<SortedSetCombineRequest>("ZDIFF", "2", "a", "b");
                Check.True(diff.Operation == SetOperationEnum.Difference && diff.Weights.Count == 0 && diff.Aggregate == SortedSetAggregateEnum.Sum, "ZDIFF defaults");
                SortedSetCombineStoreRequest store = ParserKit.Request<SortedSetCombineStoreRequest>("ZINTERSTORE", "d", "2", "a", "b", "AGGREGATE", "SUM");
                Check.Equal("d", store.Destination, "destination");
                Check.Equal(3, store.GetKeys().Count, "store keys");
                Check.Equal(SetOperationEnum.Difference, ParserKit.Request<SortedSetCombineStoreRequest>("ZDIFFSTORE", "d", "1", "a").Operation, "ZDIFFSTORE");
                SortedSetIntersectCardinalityRequest card = ParserKit.Request<SortedSetIntersectCardinalityRequest>("ZINTERCARD", "2", "a", "b", "LIMIT", "10");
                Check.True(card.Keys.Count == 2 && card.Limit == 10, "ZINTERCARD limit");
                Check.Equal(0L, ParserKit.Request<SortedSetIntersectCardinalityRequest>("ZINTERCARD", "1", "a").Limit, "no limit");
            }));

            cases.Add(ParserKit.Diff("T-PRS-ZST-08", "Combine and ZINTERCARD argument errors match Redis", async r =>
            {
                string k = r.Key("z");
                string d = r.Key("d");
                await SameErrors(r, new string[][]
                {
                    new[] { "ZUNION", "0", k },
                    new[] { "ZUNION", "-1", k },
                    new[] { "ZUNION", "x", k },
                    new[] { "ZUNION", "2", k },
                    new[] { "ZUNION", "99999999999", k },
                    new[] { "ZUNION", "1", k, "WEIGHTS" },
                    new[] { "ZUNION", "1", k, "WEIGHTS", "x" },
                    new[] { "ZUNION", "1", k, "WEIGHTS", "nan" },
                    new[] { "ZUNION", "1", k, "WEIGHTS", "1", "2" },
                    new[] { "ZUNION", "1", k, "AGGREGATE", "FOO" },
                    new[] { "ZUNION", "1", k, "AGGREGATE" },
                    new[] { "ZUNION", "1", k, "FOO" },
                    new[] { "ZINTER", "1", k, "LIMIT", "1" },
                    new[] { "ZDIFF", "1", k, "WEIGHTS", "1" },
                    new[] { "ZDIFF", "1", k, "AGGREGATE", "SUM" },
                    new[] { "ZUNIONSTORE", d, "1", k, "WITHSCORES" },
                    new[] { "ZUNIONSTORE", d, "0", k },
                    new[] { "ZINTERSTORE", d, "2", k },
                    new[] { "ZDIFFSTORE", d, "1", k, "WEIGHTS", "2" },
                    new[] { "ZDIFFSTORE", d, "x", k },
                    new[] { "ZINTERCARD", "0", k },
                    new[] { "ZINTERCARD", "x", k },
                    new[] { "ZINTERCARD", "2", k },
                    new[] { "ZINTERCARD", "1", k, "LIMIT", "-1" },
                    new[] { "ZINTERCARD", "1", k, "LIMIT", "x" },
                    new[] { "ZINTERCARD", "1", k, "LIMIT" },
                    new[] { "ZINTERCARD", "1", k, "FOO", "1" },
                    new[] { "ZINTERCARD", "1", k, "WEIGHTS", "1" },
                    new[] { "ZINTERCARD", "1", k, "WITHSCORES" }
                });
                await r.SameAccept("ZUNION", "1", k, "AGGREGATE", "count", "WITHSCORES");
                await r.SameAccept("ZINTER", "1", k, "AGGREGATE", "COUNT");
                await r.SameAccept("ZUNION", "1", k, "WEIGHTS", "1", "WEIGHTS", "inf");
                await r.SameAccept("ZUNION", "1", k, "AGGREGATE", "MIN", "AGGREGATE", "MAX", "WITHSCORES", "WITHSCORES");
                await r.SameAccept("ZDIFF", "1", k, "WITHSCORES");
                await r.SameAccept("ZINTERCARD", "1", k, "LIMIT", "1", "LIMIT", "0");
            }));

            cases.Add(ParserKit.Diff("T-PRS-ZST-09", "Score, rank, range, and count replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("z");
                string d = r.Key("d");
                foreach (ReplyProtocolEnum p in Protocols)
                {
                    await r.Run("DEL", k, d);
                    await Same<SortedSetAddRequest, SortedSetAddResult>(r, p, new SortedSetAddResult { Count = 3 }, "ZADD", k, "1", "a", "2.5", "b", "-inf", "c");
                    await Same<SortedSetAddRequest, SortedSetAddResult>(r, p, new SortedSetAddResult { Score = 3.5 }, "ZADD", k, "INCR", "1", "b");
                    await Same<SortedSetAddRequest, SortedSetAddResult>(r, p, new SortedSetAddResult { Score = null }, "ZADD", k, "XX", "INCR", "1", "nope");
                    await Same<SortedSetAddRequest, SortedSetAddResult>(r, p, new SortedSetAddResult { Score = 1.25 }, "ZINCRBY", k, "0.25", "a");
                    await Same<KeyRequest, CountResult>(r, p, new CountResult { Count = 3 }, "ZCARD", k);
                    await Same<SortedSetMembersRequest, SortedSetScoresResult>(r, p, Scores(3.5), "ZSCORE", k, "b");
                    await Same<SortedSetMembersRequest, SortedSetScoresResult>(r, p, Scores(Double.NegativeInfinity), "ZSCORE", k, "c");
                    await Same<SortedSetMembersRequest, SortedSetScoresResult>(r, p, Scores(new double?[] { null }), "ZSCORE", k, "nope");
                    await Same<SortedSetMembersRequest, SortedSetScoresResult>(r, p, Scores(1.25, null), "ZMSCORE", k, "a", "nope");
                    await Same<SortedSetRankRequest, SortedSetRankResult>(r, p, new SortedSetRankResult { Found = true, Rank = 1 }, "ZRANK", k, "a");
                    await Same<SortedSetRankRequest, SortedSetRankResult>(r, p, new SortedSetRankResult { Found = true, Rank = 0, Score = 3.5 }, "ZREVRANK", k, "b", "WITHSCORE");
                    await Same<SortedSetRankRequest, SortedSetRankResult>(r, p, new SortedSetRankResult(), "ZRANK", k, "nope");
                    await Same<SortedSetRankRequest, SortedSetRankResult>(r, p, new SortedSetRankResult(), "ZRANK", k, "nope", "WITHSCORE");
                    await Same<SortedSetCountRequest, CountResult>(r, p, new CountResult { Count = 2 }, "ZCOUNT", k, "(-inf", "+inf");
                    await Same<SortedSetLexCountRequest, CountResult>(r, p, new CountResult { Count = 3 }, "ZLEXCOUNT", k, "-", "+");
                    SortedSetEntriesResult all = Entries(E("c", Double.NegativeInfinity), E("a", 1.25), E("b", 3.5));
                    await Same<SortedSetRangeRequest, SortedSetEntriesResult>(r, p, all, "ZRANGE", k, "0", "-1");
                    await Same<SortedSetRangeRequest, SortedSetEntriesResult>(r, p, all, "ZRANGE", k, "0", "-1", "WITHSCORES");
                    await Same<SortedSetRangeRequest, SortedSetEntriesResult>(r, p, Entries(E("b", 3.5), E("a", 1.25)), "ZREVRANGEBYSCORE", k, "+inf", "0", "WITHSCORES");
                    await Same<SortedSetRangeRequest, SortedSetEntriesResult>(r, p, Entries(), "ZRANGEBYLEX", k, "[x", "[y");
                    await Same<SortedSetRangeStoreRequest, CountResult>(r, p, new CountResult { Count = 2 }, "ZRANGESTORE", d, k, "0", "1");
                    await Same<SortedSetCombineRequest, SortedSetEntriesResult>(r, p, Entries(E("c", Double.NegativeInfinity), E("a", 2.5), E("b", 7)), "ZUNION", "1", k, "WEIGHTS", "2", "WITHSCORES");
                    await Same<SortedSetCombineRequest, SortedSetEntriesResult>(r, p, Entries(E("c", 1), E("a", 1)), "ZINTER", "2", k, d);
                    await Same<SortedSetCombineStoreRequest, CountResult>(r, p, new CountResult { Count = 1 }, "ZDIFFSTORE", d, "2", k, d);
                    await Same<SortedSetIntersectCardinalityRequest, CountResult>(r, p, new CountResult { Count = 1 }, "ZINTERCARD", "2", k, d, "LIMIT", "5");
                    await Same<MemberScanRequest, SortedSetScanResult>(r, p, new SortedSetScanResult { NextCursor = 0, Entries = new List<SortedSetEntry> { E("b", 3.5) } }, "ZSCAN", k, "0", "MATCH", "b");
                    await Same<SortedSetRemoveRangeRequest, CountResult>(r, p, new CountResult { Count = 1 }, "ZREMRANGEBYSCORE", k, "-inf", "(0");
                    await Same<SortedSetMembersRequest, CountResult>(r, p, new CountResult { Count = 1 }, "ZREM", k, "a", "nope");
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-ZST-10", "Pop, random, move, and blocking replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("z");
                string d = r.Key("d");
                string none = r.Key("none");
                foreach (ReplyProtocolEnum p in Protocols)
                {
                    await r.Run("DEL", k, d);
                    await r.Run("ZADD", k, "1", "a", "2", "b", "3", "c", "4", "e", "5", "f", "6", "g", "7", "h");
                    await Same<SortedSetPopRequest, SortedSetEntriesResult>(r, p, Entries(E("a", 1)), "ZPOPMIN", k);
                    await Same<SortedSetPopRequest, SortedSetEntriesResult>(r, p, Entries(E("h", 7)), "ZPOPMAX", k, "1");
                    await Same<SortedSetPopRequest, SortedSetEntriesResult>(r, p, Entries(E("b", 2), E("c", 3)), "ZPOPMIN", k, "2");
                    await Same<SortedSetPopRequest, SortedSetEntriesResult>(r, p, Entries(), "ZPOPMIN", none);
                    await Same<SortedSetPopRequest, SortedSetEntriesResult>(r, p, Entries(), "ZPOPMIN", none, "3");
                    await Same<SortedSetMultiPopRequest, SortedSetMultiPopResult>(r, p, new SortedSetMultiPopResult { Key = k, Entries = new List<SortedSetEntry> { E("g", 6) } }, "ZMPOP", "2", none, k, "MAX");
                    await Same<SortedSetMultiPopRequest, SortedSetMultiPopResult>(r, p, new SortedSetMultiPopResult(), "ZMPOP", "1", none, "MIN");
                    await Same<SortedSetMultiPopRequest, SortedSetMultiPopResult>(r, p, new SortedSetMultiPopResult { Key = k, Entries = new List<SortedSetEntry> { E("e", 4) } }, "BZPOPMIN", none, k, "0.01");
                    await Same<SortedSetMultiPopRequest, SortedSetMultiPopResult>(r, p, new SortedSetMultiPopResult(), "BZPOPMAX", none, "0.01");
                    await Same<SortedSetMultiPopRequest, SortedSetMultiPopResult>(r, p, new SortedSetMultiPopResult(), "BZMPOP", "0.01", "1", none, "MIN");
                    await Same<SortedSetRandomMemberRequest, SortedSetEntriesResult>(r, p, Entries(E("f", 5)), "ZRANDMEMBER", k);
                    await Same<SortedSetRandomMemberRequest, SortedSetEntriesResult>(r, p, Entries(E("f", 5)), "ZRANDMEMBER", k, "1", "WITHSCORES");
                    await Same<SortedSetRandomMemberRequest, SortedSetEntriesResult>(r, p, Entries(E("f", 5)), "ZRANDMEMBER", k, "5");
                    await Same<SortedSetRandomMemberRequest, SortedSetEntriesResult>(r, p, Entries(), "ZRANDMEMBER", none);
                    await Same<SortedSetRandomMemberRequest, SortedSetEntriesResult>(r, p, Entries(), "ZRANDMEMBER", none, "2", "WITHSCORES");
                    await Same<SortedSetMoveRequest, SortedSetEntriesResult>(r, p, Entries(E("f", 5)), "ZMOVE", k, d, "MIN");
                    await Same<SortedSetMoveRequest, SortedSetEntriesResult>(r, p, Entries(), "ZMOVE", none, d, "BYSCORE", "-inf", "+inf");
                    await Same<SortedSetMoveRequest, SortedSetEntriesResult>(r, p, Entries(), "BZMOVE", none, d, "MAX", "0.01");
                    await Same<SortedSetMoveMembersRequest, SortedSetEntriesResult>(r, p, Entries(E("f", 5)), "ZMOVEMEMBER", d, k, "MEMBERS", "1", "f");
                    await Same<SortedSetMoveMembersRequest, SortedSetEntriesResult>(r, p, Entries(), "ZMOVEMEMBER", d, k, "MEMBERS", "1", "zz");
                    await Same<SortedSetMoveRequest, SortedSetEntriesResult>(r, p, Entries(E("f", 5)), "BZMOVE", k, d, "MIN", "0.01", "COUNT", "3");
                }
            }));
        }

        private static readonly ReplyProtocolEnum[] Protocols = new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 };

        private static async Task SameErrors(RedisPair r, string[][] commands)
        {
            foreach (string[] c in commands) await r.SameError(c);
        }

        private static async Task Same<TRequest, TResult>(RedisPair r, ReplyProtocolEnum p, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            await r.SameReply(p, ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, p), args);
        }

        private static SortedSetEntry E(string member, double score)
        {
            return new SortedSetEntry(Encoding.UTF8.GetBytes(member), score);
        }

        private static SortedSetEntriesResult Entries(params SortedSetEntry[] entries)
        {
            return new SortedSetEntriesResult { Entries = new List<SortedSetEntry>(entries) };
        }

        private static SortedSetScoresResult Scores(params double?[] scores)
        {
            return new SortedSetScoresResult { Scores = new List<double?>(scores) };
        }

        private static string Text(byte[] bytes)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
