namespace Test.Shared.Suites.Parsing
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.HyperLogLogs;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-HLL: <c>PFADD</c>, <c>PFCOUNT</c>, <c>PFMERGE</c>.
    /// </summary>
    internal static class HyperLogLogParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-HLL-01", "PFADD, PFCOUNT, and PFMERGE build their requests", () =>
            {
                HyperLogLogAddRequest add = ParserKit.Request<HyperLogLogAddRequest>("pfadd", "k", "a", "b");
                Check.Equal("k", add.Key, "key");
                Check.Equal(2, add.Elements.Count, "elements");
                Check.Equal(0, ParserKit.Request<HyperLogLogAddRequest>("PFADD", "k").Elements.Count, "no elements");
                KeysRequest count = ParserKit.Request<KeysRequest>("PFCOUNT", "a", "b", "a");
                Check.Equal(3, count.Keys.Count, "count keys keep duplicates");
                HyperLogLogMergeRequest merge = ParserKit.Request<HyperLogLogMergeRequest>("PFMERGE", "d", "s1", "s2");
                Check.Equal("d", merge.Destination, "destination");
                Check.Equal(2, merge.Sources.Count, "sources");
                Check.Equal(3, merge.GetKeys().Count, "merge keys");
            }));

            cases.Add(ParserKit.Diff("T-PRS-HLL-02", "Arity errors match Redis", async r =>
            {
                await r.SameError("PFADD");
                await r.SameError("PFCOUNT");
                await r.SameError("PFMERGE");
            }));

            cases.Add(ParserKit.Diff("T-PRS-HLL-03", "Replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("h");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", k);
                    await r.SameReply(p, ParserKit.Map<HyperLogLogAddRequest, BooleanResult>(ParserKit.Parse("PFADD", k, "x"), new BooleanResult { Value = true }, p), "PFADD", k, "x");
                    await r.SameReply(p, ParserKit.Map<HyperLogLogAddRequest, BooleanResult>(ParserKit.Parse("PFADD", k, "x"), new BooleanResult { Value = false }, p), "PFADD", k, "x");
                    await r.SameReply(p, ParserKit.Map<KeysRequest, CountResult>(ParserKit.Parse("PFCOUNT", k), new CountResult { Count = 1 }, p), "PFCOUNT", k);
                    await r.SameReply(p, ParserKit.Map<HyperLogLogMergeRequest, OkResult>(ParserKit.Parse("PFMERGE", k), new OkResult(), p), "PFMERGE", k);
                }
            }));
        }
    }
}
