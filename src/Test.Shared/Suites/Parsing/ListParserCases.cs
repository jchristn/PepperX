namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Lists;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-LST: the list commands, including the blocking forms and <c>LMOVEM</c>.
    /// </summary>
    internal static class ListParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-LST-01", "List commands build their requests", () =>
            {
                ListPushRequest push = ParserKit.Request<ListPushRequest>("rpushx", "k", "a", "b");
                Check.Equal(ListEndEnum.Right, push.End, "RPUSHX end");
                Check.True(push.OnlyIfExists, "RPUSHX only if exists");
                Check.Equal(2, push.Elements.Count, "elements");
                ListPushRequest lpush = ParserKit.Request<ListPushRequest>("LPUSH", "k", "a");
                Check.True(lpush.End == ListEndEnum.Left && !lpush.OnlyIfExists, "LPUSH");

                Check.False(ParserKit.Request<ListPopRequest>("LPOP", "k").Count.HasValue, "LPOP without count");
                ListPopRequest pop = ParserKit.Request<ListPopRequest>("RPOP", "k", "0");
                Check.Equal(ListEndEnum.Right, pop.End, "RPOP end");
                Check.Equal(0L, pop.Count!.Value, "RPOP count 0");

                ListRangeRequest range = ParserKit.Request<ListRangeRequest>("LRANGE", "k", "-3", "9223372036854775807");
                Check.Equal(-3L, range.Start, "start");
                Check.Equal(Int64.MaxValue, range.Stop, "stop");
                Check.False(ParserKit.Request<ListInsertRequest>("LINSERT", "k", "after", "p", "e").Before, "AFTER");
                Check.True(ParserKit.Request<ListInsertRequest>("LINSERT", "k", "BEFORE", "p", "e").Before, "BEFORE");

                ListPositionRequest pos = ParserKit.Request<ListPositionRequest>("LPOS", "k", "e", "RANK", "-2", "COUNT", "0", "MAXLEN", "7", "RANK", "3");
                Check.Equal(3L, pos.Rank, "last RANK wins");
                Check.Equal(0L, pos.Count!.Value, "COUNT 0");
                Check.Equal(7L, pos.MaxLength, "MAXLEN");
                Check.False(ParserKit.Request<ListPositionRequest>("LPOS", "k", "e").Count.HasValue, "no COUNT");

                ListMoveRequest move = ParserKit.Request<ListMoveRequest>("LMOVE", "s", "d", "right", "LEFT");
                Check.True(move.From == ListEndEnum.Right && move.To == ListEndEnum.Left, "LMOVE ends");
                ListMoveRequest rpl = ParserKit.Request<ListMoveRequest>("RPOPLPUSH", "s", "d");
                Check.True(rpl.From == ListEndEnum.Right && rpl.To == ListEndEnum.Left && rpl.Destination == "d", "RPOPLPUSH");
                Check.False(ParserKit.Parse("LMOVE", "s", "d", "LEFT", "LEFT").BlockTimeoutSeconds.HasValue, "LMOVE does not block");

                ListMultiPopRequest mpop = ParserKit.Request<ListMultiPopRequest>("LMPOP", "2", "a", "b", "RIGHT", "COUNT", "4");
                Check.Equal(2, mpop.Keys.Count, "LMPOP keys");
                Check.Equal(ListEndEnum.Right, mpop.End, "LMPOP end");
                Check.Equal(4L, mpop.Count, "LMPOP count");
                Check.Equal(2, ParserKit.Parse("LMPOP", "2", "a", "b", "LEFT").Keys.Count, "LMPOP command keys");

                ListMoveManyRequest many = ParserKit.Request<ListMoveManyRequest>("LMOVEM", "s", "d", "LEFT", "RIGHT");
                Check.True(many.CountMode == ListMoveCountModeEnum.One && many.Count == 1, "LMOVEM default one");
                many = ParserKit.Request<ListMoveManyRequest>("LMOVEM", "s", "d", "LEFT", "RIGHT", "exactly", "3", "bulk");
                Check.True(many.CountMode == ListMoveCountModeEnum.Exactly && many.Count == 3 && many.Order == ListMoveOrderEnum.Bulk, "EXACTLY BULK");
                many = ParserKit.Request<ListMoveManyRequest>("LMOVEM", "s", "d", "LEFT", "RIGHT", "COUNT", "2", "OBO");
                Check.True(many.CountMode == ListMoveCountModeEnum.UpTo && many.Order == ListMoveOrderEnum.OneByOne, "COUNT OBO");

                DataTypeCommand blpop = ParserKit.Parse("BLPOP", "a", "b", "1.5");
                ListMultiPopRequest blReq = (ListMultiPopRequest)blpop.Request;
                Check.Equal(1.5, blpop.BlockTimeoutSeconds!.Value, "BLPOP timeout");
                Check.Equal(2, blReq.Keys.Count, "BLPOP keys");
                Check.True(blReq.End == ListEndEnum.Left && blReq.Count == 1, "BLPOP pops one from the left");
                Check.Equal(ListEndEnum.Right, ((ListMultiPopRequest)ParserKit.Parse("BRPOP", "a", "0").Request).End, "BRPOP end");
                Check.Equal(0.0, ParserKit.Parse("BRPOP", "a", "0").BlockTimeoutSeconds!.Value, "0 blocks forever");
                DataTypeCommand blmove = ParserKit.Parse("BLMOVE", "s", "d", "LEFT", "RIGHT", "2");
                Check.True(blmove.Request is ListMoveRequest && blmove.BlockTimeoutSeconds == 2.0, "BLMOVE");
                DataTypeCommand brpl = ParserKit.Parse("BRPOPLPUSH", "s", "d", "0.25");
                Check.True(brpl.Request is ListMoveRequest && brpl.BlockTimeoutSeconds == 0.25, "BRPOPLPUSH");
                DataTypeCommand blmpop = ParserKit.Parse("BLMPOP", "3", "1", "a", "LEFT", "COUNT", "2");
                Check.True(blmpop.BlockTimeoutSeconds == 3.0 && ((ListMultiPopRequest)blmpop.Request).Count == 2, "BLMPOP");
                DataTypeCommand blmovem = ParserKit.Parse("BLMOVEM", "s", "d", "LEFT", "RIGHT", "1", "COUNT", "5", "OBO");
                Check.True(blmovem.BlockTimeoutSeconds == 1.0 && ((ListMoveManyRequest)blmovem.Request).Count == 5, "BLMOVEM");
            }));

            cases.Add(ParserKit.Diff("T-PRS-LST-02", "Argument errors match Redis", async r =>
            {
                string k = r.Key("missing");
                string d = r.Key("dest");
                string[][] all = new string[][]
                {
                    new string[] { "LPOP", k, "x" },
                    new string[] { "LPOP", k, "-1" },
                    new string[] { "RPOP", k, "1", "2" },
                    new string[] { "LRANGE", k, "x", "1" },
                    new string[] { "LRANGE", k, "0", "x" },
                    new string[] { "LTRIM", k, "0", "x" },
                    new string[] { "LREM", k, "x", "a" },
                    new string[] { "LINSERT", k, "FOO", "a", "b" },
                    new string[] { "LPOS", k, "a", "RANK", "0" },
                    new string[] { "LPOS", k, "a", "RANK", "x" },
                    new string[] { "LPOS", k, "a", "RANK", "-9223372036854775808" },
                    new string[] { "LPOS", k, "a", "RANK", "9223372036854775808" },
                    new string[] { "LPOS", k, "a", "COUNT", "-1" },
                    new string[] { "LPOS", k, "a", "COUNT", "x" },
                    new string[] { "LPOS", k, "a", "MAXLEN", "-1" },
                    new string[] { "LPOS", k, "a", "MAXLEN", "x" },
                    new string[] { "LPOS", k, "a", "FOO" },
                    new string[] { "LPOS", k, "a", "RANK" },
                    new string[] { "LMOVE", k, d, "FOO", "LEFT" },
                    new string[] { "LMOVE", k, d, "LEFT", "FOO" },
                    new string[] { "LMPOP", "0", k, "LEFT" },
                    new string[] { "LMPOP", "x", k, "LEFT" },
                    new string[] { "LMPOP", "-1", k, "LEFT" },
                    new string[] { "LMPOP", "9223372036854775808", k, "LEFT" },
                    new string[] { "LMPOP", "2", k, "LEFT" },
                    new string[] { "LMPOP", "2147483648", k, "LEFT" },
                    new string[] { "LMPOP", "1", k, "FOO" },
                    new string[] { "LMPOP", "1", k, "LEFT", "COUNT" },
                    new string[] { "LMPOP", "1", k, "LEFT", "COUNT", "0" },
                    new string[] { "LMPOP", "1", k, "LEFT", "COUNT", "x" },
                    new string[] { "LMPOP", "1", k, "LEFT", "COUNT", "1", "COUNT", "2" },
                    new string[] { "LMPOP", "1", k, "LEFT", "FOO" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "COUNT", "2" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "OBO" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "BULK", "COUNT", "2" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "COUNT", "x", "OBO" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "COUNT", "x", "FOO" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "EXACTLY", "0", "BULK" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "EXACTLY", "-1", "OBO" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "FOO", "1", "OBO" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "COUNT", "1", "OBO", "BULK" },
                    new string[] { "LMOVEM", k, d, "LEFT", "RIGHT", "COUNT", "1", "FOO" },
                    new string[] { "LMOVEM", k, d, "FOO", "RIGHT", "COUNT", "x", "OBO" },
                    new string[] { "BLPOP", k, "x" },
                    new string[] { "BLPOP", k, "-1" },
                    new string[] { "BLPOP", k, "nan" },
                    new string[] { "BLPOP", k, "inf" },
                    new string[] { "BLPOP", k, "-inf" },
                    new string[] { "BRPOP", k, d, "1e300" },
                    new string[] { "BLMOVE", k, d, "LEFT", "RIGHT", "x" },
                    new string[] { "BLMOVE", k, d, "FOO", "RIGHT", "x" },
                    new string[] { "BRPOPLPUSH", k, d, "-0.5" },
                    new string[] { "BLMPOP", "x", "0", k, "LEFT" },
                    new string[] { "BLMPOP", "x", "1", k, "FOO" },
                    new string[] { "BLMPOP", "-1", "1", k, "LEFT" },
                    new string[] { "BLMPOP", "0.01", "1", k, "LEFT", "COUNT", "0" },
                    new string[] { "BLMOVEM", k, d, "LEFT", "RIGHT", "x" },
                    new string[] { "BLMOVEM", k, d, "LEFT", "RIGHT", "x", "COUNT", "0", "OBO" },
                    new string[] { "BLMOVEM", k, d, "FOO", "RIGHT", "x" },
                    new string[] { "BLMOVEM", k, d, "LEFT", "RIGHT", "0.01", "COUNT", "1" },
                    new string[] { "BLMOVEM", k, d, "LEFT", "RIGHT", "-1", "COUNT", "1", "OBO" }
                };
                foreach (string[] a in all) await r.SameError(a);

                string l = r.Key("l");
                await r.Run("RPUSH", l, "a");
                await r.SameError("LINDEX", l, "x");
                await r.SameError("LSET", l, "x", "b");
            }));

            cases.Add(ParserKit.Diff("T-PRS-LST-03", "Option forms Redis accepts parse", async r =>
            {
                string k = r.Key("l");
                string d = r.Key("d");
                await r.Run("RPUSH", k, "a", "b");
                string[][] all = new string[][]
                {
                    new string[] { "LPOS", k, "a", "RANK", "1", "RANK", "-1" },
                    new string[] { "LPOS", k, "a", "COUNT", "0", "MAXLEN", "0" },
                    new string[] { "LPOS", k, "a", "rank", "-9223372036854775807" },
                    new string[] { "LMPOP", "1", r.Key("none"), "left", "count", "9223372036854775807" },
                    new string[] { "LMOVEM", k, d, "left", "right", "count", "1", "obo" },
                    new string[] { "LMOVEM", r.Key("none"), d, "LEFT", "RIGHT", "EXACTLY", "9223372036854775807", "BULK" },
                    new string[] { "BLPOP", d, k, "0.01" },
                    new string[] { "BLMPOP", "1e-3", "1", k, "RIGHT" }
                };
                foreach (string[] a in all) await r.SameAccept(a);
            }));

            cases.Add(ParserKit.Diff("T-PRS-LST-04", "Replies match Redis in RESP2 and RESP3", async r =>
            {
                string l = r.Key("l");
                string l2 = r.Key("l2");
                string l3 = r.Key("l3");
                string none = r.Key("none");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", l, l2, l3);
                    await Same<ListPushRequest, CountResult>(r, p, new CountResult { Count = 3 }, "RPUSH", l, "a", "b", "c");
                    await Same<ListPushRequest, CountResult>(r, p, new CountResult { Count = 0 }, "LPUSHX", none, "x");
                    await Same<ListPopRequest, ListElementsResult>(r, p, Found("a"), "LPOP", l);
                    await Same<ListPopRequest, ListElementsResult>(r, p, new ListElementsResult(), "LPOP", none);
                    await Same<ListPopRequest, ListElementsResult>(r, p, new ListElementsResult(), "RPOP", none, "2");
                    await Same<ListPopRequest, ListElementsResult>(r, p, Found(), "LPOP", l, "0");
                    await Same<KeyRequest, CountResult>(r, p, new CountResult { Count = 2 }, "LLEN", l);
                    await Same<ListRangeRequest, ListElementsResult>(r, p, Found("b", "c"), "LRANGE", l, "0", "-1");
                    await Same<ListRangeRequest, ListElementsResult>(r, p, new ListElementsResult(), "LRANGE", none, "0", "-1");
                    await Same<ListIndexRequest, ListElementResult>(r, p, new ListElementResult { Element = B("b") }, "LINDEX", l, "0");
                    await Same<ListIndexRequest, ListElementResult>(r, p, new ListElementResult(), "LINDEX", l, "9");
                    await Same<ListSetRequest, OkResult>(r, p, new OkResult(), "LSET", l, "0", "B");
                    await Same<ListInsertRequest, CountResult>(r, p, new CountResult { Count = 3 }, "LINSERT", l, "BEFORE", "c", "x");
                    await Same<ListInsertRequest, CountResult>(r, p, new CountResult { Count = -1 }, "LINSERT", l, "AFTER", "nope", "y");
                    await Same<ListRemoveRequest, CountResult>(r, p, new CountResult { Count = 1 }, "LREM", l, "0", "x");
                    await Same<ListPositionRequest, ListPositionResult>(r, p, new ListPositionResult { Positions = new List<long> { 1 } }, "LPOS", l, "c");
                    await Same<ListPositionRequest, ListPositionResult>(r, p, new ListPositionResult(), "LPOS", l, "z");
                    await Same<ListPositionRequest, ListPositionResult>(r, p, new ListPositionResult { Positions = new List<long> { 1 } }, "LPOS", l, "c", "COUNT", "0");
                    await Same<ListPositionRequest, ListPositionResult>(r, p, new ListPositionResult(), "LPOS", l, "z", "COUNT", "0");
                    await Same<ListMoveRequest, ListElementResult>(r, p, new ListElementResult { Element = B("B") }, "LMOVE", l, l2, "LEFT", "RIGHT");
                    await Same<ListMoveRequest, ListElementResult>(r, p, new ListElementResult(), "RPOPLPUSH", none, l2);
                    await Same<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult { Key = l, Elements = new List<byte[]> { B("c") } }, "LMPOP", "2", none, l, "LEFT", "COUNT", "5");
                    await Same<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult(), "LMPOP", "1", none, "LEFT");
                    await Same<ListMoveManyRequest, ListElementsResult>(r, p, Found("B"), "LMOVEM", l2, l3, "LEFT", "RIGHT", "COUNT", "5", "OBO");
                    await Same<ListMoveManyRequest, ListElementsResult>(r, p, new ListElementsResult(), "LMOVEM", none, l3, "LEFT", "RIGHT");
                    await Same<ListTrimRequest, OkResult>(r, p, new OkResult(), "LTRIM", l3, "0", "-1");

                    await r.Run("RPUSH", l, "p", "q", "s", "t");
                    await Same<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult { Key = l, Elements = new List<byte[]> { B("p") } }, "BLPOP", none, l, "1");
                    await Same<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult { Key = l, Elements = new List<byte[]> { B("t") } }, "BRPOP", l, "1");
                    await Same<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult(), "BLPOP", none, "0.01");
                    await Same<ListMoveRequest, ListElementResult>(r, p, new ListElementResult { Element = B("q") }, "BLMOVE", l, l3, "LEFT", "LEFT", "1");
                    await Same<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult { Key = l, Elements = new List<byte[]> { B("s") } }, "BLMPOP", "1", "1", l, "RIGHT", "COUNT", "3");
                    await Same<ListMoveManyRequest, ListElementsResult>(r, p, Found("q", "B"), "BLMOVEM", l3, l, "LEFT", "RIGHT", "1", "EXACTLY", "2", "OBO");
                    await Same<ListMoveManyRequest, ListElementsResult>(r, p, new ListElementsResult(), "BLMOVEM", none, l, "LEFT", "RIGHT", "0.01");

                    // Executed directly the blocking forms reply as inside MULTI: BLMOVE and BRPOPLPUSH send a null
                    // bulk string there (a timed-out block sends a null array instead; that reply is the blocking
                    // registry's).
                    await SameInMulti<ListMoveRequest, ListElementResult>(r, p, new ListElementResult(), "BRPOPLPUSH", none, l3, "0");
                    await SameInMulti<ListMoveRequest, ListElementResult>(r, p, new ListElementResult(), "BLMOVE", none, l3, "LEFT", "RIGHT", "0");
                    await SameInMulti<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult(), "BLPOP", none, "0");
                    await SameInMulti<ListMultiPopRequest, ListMultiPopResult>(r, p, new ListMultiPopResult(), "BLMPOP", "0", "1", none, "LEFT");
                    await SameInMulti<ListMoveManyRequest, ListElementsResult>(r, p, new ListElementsResult(), "BLMOVEM", none, l3, "LEFT", "RIGHT", "0");
                }
            }));
        }

        private static async Task SameInMulti<TRequest, TResult>(RedisPair r, ReplyProtocolEnum p, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            string mine = ParserKit.Wire(ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, p), p);
            await r.Run(p, "MULTI");
            await r.Run(p, args);
            string exec = await r.Run(p, "EXEC");
            Check.Equal("*1\r\n" + mine, exec, p + " reply inside MULTI for '" + String.Join(" ", args) + "'");
        }

        private static Task Same<TRequest, TResult>(RedisPair r, ReplyProtocolEnum p, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            return r.SameReply(p, ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, p), args);
        }

        private static ListElementsResult Found(params string[] elements)
        {
            ListElementsResult result = new ListElementsResult { Exists = true };
            foreach (string e in elements) result.Elements.Add(B(e));
            return result;
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }
    }
}
