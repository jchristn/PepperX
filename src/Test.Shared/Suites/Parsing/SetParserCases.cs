namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-SET: the set commands.
    /// </summary>
    internal static class SetParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-SET-01", "Set commands build their requests", () =>
            {
                SetMembersRequest add = ParserKit.Request<SetMembersRequest>("sadd", "k", "a", "b", "a");
                Check.Equal("k", add.Key, "key");
                Check.Equal(3, add.Members.Count, "members keep duplicates");
                Check.Equal(1, ParserKit.Request<SetMembersRequest>("SISMEMBER", "k", "a").Members.Count, "SISMEMBER one member");
                Check.False(ParserKit.Request<SetPopRequest>("SPOP", "k").Count.HasValue, "SPOP without count");
                Check.Equal(0L, ParserKit.Request<SetPopRequest>("SPOP", "k", "0").Count!.Value, "SPOP 0");
                Check.Equal(-9223372036854775807L, ParserKit.Request<SetRandomMemberRequest>("SRANDMEMBER", "k", "-9223372036854775807").Count!.Value, "SRANDMEMBER -LONG_MAX");
                SetMoveRequest move = ParserKit.Request<SetMoveRequest>("SMOVE", "s", "d", "m");
                Check.True(move.Source == "s" && move.Destination == "d" && Encoding.UTF8.GetString(move.Member) == "m", "SMOVE");

                SetCombineRequest inter = ParserKit.Request<SetCombineRequest>("SINTER", "a", "b");
                Check.Equal(SetOperationEnum.Intersect, inter.Operation, "SINTER");
                Check.Equal(2, inter.Keys.Count, "SINTER keys");
                Check.Equal(SetOperationEnum.Union, ParserKit.Request<SetCombineRequest>("SUNION", "a").Operation, "SUNION");
                Check.Equal(SetOperationEnum.Difference, ParserKit.Request<SetCombineRequest>("SDIFF", "a").Operation, "SDIFF");
                SetCombineStoreRequest store = ParserKit.Request<SetCombineStoreRequest>("SDIFFSTORE", "d", "a", "b");
                Check.True(store.Operation == SetOperationEnum.Difference && store.Destination == "d" && store.Keys.Count == 2, "SDIFFSTORE");
                Check.Equal(3, ParserKit.Parse("SUNIONSTORE", "d", "a", "b").Keys.Count, "store command keys");

                SetCombineCardinalityRequest card = ParserKit.Request<SetCombineCardinalityRequest>("SINTERCARD", "2", "a", "b", "LIMIT", "5", "limit", "3");
                Check.Equal(SetOperationEnum.Intersect, card.Operation, "SINTERCARD");
                Check.Equal(2, card.Keys.Count, "SINTERCARD keys");
                Check.Equal(3L, card.Limit, "last LIMIT wins");
                Check.Equal(0L, ParserKit.Request<SetCombineCardinalityRequest>("SUNIONCARD", "1", "a").Limit, "no LIMIT");
                Check.Equal(SetOperationEnum.Difference, ParserKit.Request<SetCombineCardinalityRequest>("SDIFFCARD", "1", "a").Operation, "SDIFFCARD");

                MemberScanRequest scan = ParserKit.Request<MemberScanRequest>("SSCAN", "k", "7", "MATCH", "x*", "COUNT", "100");
                Check.Equal(7UL, scan.Cursor, "cursor");
                Check.Equal("x*", Encoding.UTF8.GetString(scan.Pattern!), "pattern");
                Check.Equal(100L, scan.Count, "COUNT");
                Check.False(scan.NoValues, "no NOVALUES");
            }));

            cases.Add(ParserKit.Diff("T-PRS-SET-02", "Argument errors match Redis", async r =>
            {
                string k = r.Key("missing");
                string[][] all = new string[][]
                {
                    new string[] { "SPOP", k, "x" },
                    new string[] { "SPOP", k, "-1" },
                    new string[] { "SPOP", k, "1", "2" },
                    new string[] { "SPOP", k, "x", "2" },
                    new string[] { "SRANDMEMBER", k, "x" },
                    new string[] { "SRANDMEMBER", k, "1", "2" },
                    new string[] { "SRANDMEMBER", k, "-9223372036854775808" },
                    new string[] { "SRANDMEMBER", k, "9223372036854775808" },
                    new string[] { "SINTERCARD", "0", k },
                    new string[] { "SINTERCARD", "x", k },
                    new string[] { "SINTERCARD", "9223372036854775808", k },
                    new string[] { "SINTERCARD", "2", k },
                    new string[] { "SUNIONCARD", "2147483648", k },
                    new string[] { "SDIFFCARD", "1", k, "LIMIT" },
                    new string[] { "SINTERCARD", "1", k, "LIMIT", "-1" },
                    new string[] { "SINTERCARD", "1", k, "LIMIT", "x" },
                    new string[] { "SINTERCARD", "1", k, "FOO" },
                    new string[] { "SINTERCARD", "1", k, "FOO", "1" },
                    new string[] { "SSCAN", k, "x" },
                    new string[] { "SSCAN", k, "-1" }
                };
                foreach (string[] a in all) await r.SameError(a);

                string s = r.Key("s");
                await r.Run("SADD", s, "a");
                string[][] existing = new string[][]
                {
                    new string[] { "SSCAN", s, "0", "NOVALUES" },
                    new string[] { "SSCAN", s, "0", "COUNT", "0" },
                    new string[] { "SSCAN", s, "0", "COUNT", "x" },
                    new string[] { "SSCAN", s, "0", "MATCH" },
                    new string[] { "SSCAN", s, "0", "TYPE", "set" }
                };
                foreach (string[] a in existing) await r.SameError(a);
            }));

            cases.Add(ParserKit.Diff("T-PRS-SET-03", "Option forms Redis accepts parse", async r =>
            {
                string s = r.Key("s");
                await r.Run("SADD", s, "a");
                string[][] all = new string[][]
                {
                    new string[] { "SINTERCARD", "1", s, "LIMIT", "1", "LIMIT", "2" },
                    new string[] { "SUNIONCARD", "1", s, "limit", "0" },
                    new string[] { "SSCAN", s, "0", "match", "a", "count", "1", "MATCH", "*" },
                    new string[] { "SRANDMEMBER", r.Key("none"), "-9223372036854775807" },
                    new string[] { "SPOP", s, "0" }
                };
                foreach (string[] a in all) await r.SameAccept(a);
            }));

            cases.Add(ParserKit.Diff("T-PRS-SET-04", "Replies match Redis in RESP2 and RESP3", async r =>
            {
                string s = r.Key("s");
                string t = r.Key("t");
                string d = r.Key("d");
                string none = r.Key("none");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", s, t, d);
                    await Same<SetMembersRequest, CountResult>(r, p, new CountResult { Count = 1 }, "SADD", s, "a", "a");
                    await Same<SetMembersRequest, CountResult>(r, p, new CountResult { Count = 0 }, "SREM", s, "z");
                    await Same<KeyRequest, SetMembersResult>(r, p, Members("a"), "SMEMBERS", s);
                    await Same<KeyRequest, SetMembersResult>(r, p, Members(), "SMEMBERS", none);
                    await Same<SetMembersRequest, SetContainsResult>(r, p, new SetContainsResult { Flags = new List<bool> { true } }, "SISMEMBER", s, "a");
                    await Same<SetMembersRequest, SetContainsResult>(r, p, new SetContainsResult { Flags = new List<bool> { false, true } }, "SMISMEMBER", s, "z", "a");
                    await Same<KeyRequest, CountResult>(r, p, new CountResult { Count = 1 }, "SCARD", s);
                    await Same<SetRandomMemberRequest, SetMembersResult>(r, p, Members("a"), "SRANDMEMBER", s);
                    await Same<SetRandomMemberRequest, SetMembersResult>(r, p, Members(), "SRANDMEMBER", none);
                    await Same<SetRandomMemberRequest, SetMembersResult>(r, p, Members("a", "a"), "SRANDMEMBER", s, "-2");
                    await Same<SetRandomMemberRequest, SetMembersResult>(r, p, Members(), "SRANDMEMBER", none, "2");
                    await Same<SetCombineRequest, SetMembersResult>(r, p, Members("a"), "SUNION", s, none);
                    await Same<SetCombineRequest, SetMembersResult>(r, p, Members(), "SINTER", s, none);
                    await Same<SetCombineStoreRequest, CountResult>(r, p, new CountResult { Count = 1 }, "SDIFFSTORE", d, s, none);
                    await Same<SetCombineCardinalityRequest, CountResult>(r, p, new CountResult { Count = 1 }, "SINTERCARD", "2", s, d, "LIMIT", "0");
                    await Same<MemberScanRequest, SetScanResult>(r, p, new SetScanResult { Members = new List<byte[]> { B("a") } }, "SSCAN", s, "0");
                    await Same<MemberScanRequest, SetScanResult>(r, p, new SetScanResult(), "SSCAN", none, "0");
                    await Same<SetMoveRequest, BooleanResult>(r, p, new BooleanResult { Value = true }, "SMOVE", d, t, "a");
                    await Same<SetMoveRequest, BooleanResult>(r, p, new BooleanResult { Value = false }, "SMOVE", d, t, "a");
                    await Same<SetPopRequest, SetMembersResult>(r, p, Members("a"), "SPOP", t);
                    await Same<SetPopRequest, SetMembersResult>(r, p, Members(), "SPOP", none);
                    await Same<SetPopRequest, SetMembersResult>(r, p, Members(), "SPOP", none, "2");
                    await Same<SetPopRequest, SetMembersResult>(r, p, Members(), "SPOP", s, "0");
                    await Same<SetPopRequest, SetMembersResult>(r, p, Members("a"), "SPOP", s, "5");
                }
            }));
        }

        private static Task Same<TRequest, TResult>(RedisPair r, ReplyProtocolEnum p, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            return r.SameReply(p, ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, p), args);
        }

        private static SetMembersResult Members(params string[] members)
        {
            SetMembersResult result = new SetMembersResult();
            foreach (string m in members) result.Members.Add(B(m));
            return result;
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }
    }
}
