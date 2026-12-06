namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-STR: strings (<c>GET</c>, <c>SET</c> and its options, the multi-key, range, increment, <c>LCS</c>,
    /// <c>DELEX</c>, and <c>DIGEST</c> commands).
    /// </summary>
    internal static class StringParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-STR-01", "SET and GETEX options build their requests", () =>
            {
                StringSetRequest set = ParserKit.Request<StringSetRequest>("set", "k", "v");
                Check.Equal("k", set.Key, "key");
                Check.Equal("v", Encoding.UTF8.GetString(set.Value), "value");
                Check.Equal(StringConditionEnum.Always, set.Condition, "no condition");
                Check.Equal(ExpirationKindEnum.None, set.Expiration.Kind, "no expiry");
                Check.False(set.ReturnOldValue, "no GET");

                set = ParserKit.Request<StringSetRequest>("SET", "k", "v", "nx", "GET", "EX", "10");
                Check.Equal(StringConditionEnum.IfNotExists, set.Condition, "NX");
                Check.True(set.ReturnOldValue, "GET");
                Check.Equal(ExpirationKindEnum.Seconds, set.Expiration.Kind, "EX kind");
                Check.Equal(10L, set.Expiration.Value, "EX value");

                set = ParserKit.Request<StringSetRequest>("SET", "k", "v", "XX", "PX", "5", "PX", "7");
                Check.Equal(StringConditionEnum.IfExists, set.Condition, "XX");
                Check.Equal(ExpirationKindEnum.Milliseconds, set.Expiration.Kind, "PX kind");
                Check.Equal(7L, set.Expiration.Value, "the last PX wins");

                set = ParserKit.Request<StringSetRequest>("SET", "k", "v", "EXAT", "9223372036854775", "IFEQ", "a", "IFEQ", "b");
                Check.Equal(ExpirationKindEnum.UnixSeconds, set.Expiration.Kind, "EXAT");
                Check.Equal(StringConditionEnum.IfEqual, set.Condition, "IFEQ");
                Check.Equal("b", Encoding.UTF8.GetString(set.Comparand!), "the last IFEQ wins");

                Check.Equal(StringConditionEnum.IfNotEqual, ParserKit.Request<StringSetRequest>("SET", "k", "v", "IFNE", "x").Condition, "IFNE");
                Check.Equal(StringConditionEnum.IfDigestEqual, ParserKit.Request<StringSetRequest>("SET", "k", "v", "IFDEQ", "0123456789abcdef").Condition, "IFDEQ");
                Check.Equal(StringConditionEnum.IfDigestNotEqual, ParserKit.Request<StringSetRequest>("SET", "k", "v", "IFDNE", "0123456789ABCDEF").Condition, "IFDNE");
                Check.Equal(ExpirationKindEnum.KeepTtl, ParserKit.Request<StringSetRequest>("SET", "k", "v", "KEEPTTL").Expiration.Kind, "KEEPTTL");
                Check.Equal(ExpirationKindEnum.UnixMilliseconds, ParserKit.Request<StringSetRequest>("SET", "k", "v", "PXAT", "9223372036854775807").Expiration.Kind, "PXAT");

                StringSetRequest nx = ParserKit.Request<StringSetRequest>("SETNX", "k", "v");
                Check.Equal(StringConditionEnum.IfNotExists, nx.Condition, "SETNX");
                StringSetRequest setex = ParserKit.Request<StringSetRequest>("SETEX", "k", "10", "v");
                Check.Equal("v", Encoding.UTF8.GetString(setex.Value), "SETEX value is the third argument");
                Check.Equal(ExpirationKindEnum.Seconds, setex.Expiration.Kind, "SETEX seconds");
                Check.Equal(ExpirationKindEnum.Milliseconds, ParserKit.Request<StringSetRequest>("PSETEX", "k", "10", "v").Expiration.Kind, "PSETEX milliseconds");
                Check.True(ParserKit.Request<StringSetRequest>("GETSET", "k", "v").ReturnOldValue, "GETSET returns the old value");

                Check.Equal(ExpirationKindEnum.None, ParserKit.Request<StringGetExRequest>("GETEX", "k").Expiration.Kind, "GETEX alone");
                Check.Equal(ExpirationKindEnum.Persist, ParserKit.Request<StringGetExRequest>("GETEX", "k", "persist", "PERSIST").Expiration.Kind, "GETEX PERSIST");
                Check.Equal(ExpirationKindEnum.UnixMilliseconds, ParserKit.Request<StringGetExRequest>("GETEX", "k", "PXAT", "1").Expiration.Kind, "GETEX PXAT");
                Check.Equal("k", ParserKit.Request<KeyRequest>("GETDEL", "k").Key, "GETDEL");
                Check.Equal("k", ParserKit.Request<KeyRequest>("DIGEST", "k").Key, "DIGEST");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-STR-02", "Multi-key, range, increment, LCS, INCREX, and DELEX requests", () =>
            {
                Check.Equal(3, ParserKit.Request<KeysRequest>("MGET", "a", "b", "a").Keys.Count, "MGET keeps duplicates");
                StringMultiSetRequest mset = ParserKit.Request<StringMultiSetRequest>("MSET", "a", "1", "b", "2");
                Check.Equal(2, mset.Entries.Count, "MSET pairs");
                Check.Equal("b", mset.Entries[1].Key, "MSET second key");
                Check.Equal(StringConditionEnum.Always, mset.Condition, "MSET condition");
                Check.Equal(StringConditionEnum.IfNotExists, ParserKit.Request<StringMultiSetRequest>("MSETNX", "a", "1").Condition, "MSETNX");
                StringMultiSetRequest msetex = ParserKit.Request<StringMultiSetRequest>("MSETEX", "2", "a", "1", "b", "2", "XX", "KEEPTTL");
                Check.Equal(2, msetex.Entries.Count, "MSETEX pairs");
                Check.Equal(StringConditionEnum.IfExists, msetex.Condition, "MSETEX XX");
                Check.Equal(ExpirationKindEnum.KeepTtl, msetex.Expiration.Kind, "MSETEX KEEPTTL");
                Check.Equal(2, msetex.GetKeys().Count, "MSETEX keys");

                StringGetRangeRequest range = ParserKit.Request<StringGetRangeRequest>("SUBSTR", "k", "-3", "-1");
                Check.Equal(-3L, range.Start, "start");
                Check.Equal(-1L, range.End, "end");
                Check.Equal(5L, ParserKit.Request<StringSetRangeRequest>("SETRANGE", "k", "5", "x").Offset, "SETRANGE offset");
                Check.Equal(1L, ParserKit.Request<StringIncrementRequest>("INCR", "k").Delta, "INCR");
                Check.Equal(-1L, ParserKit.Request<StringIncrementRequest>("DECR", "k").Delta, "DECR");
                Check.Equal(-7L, ParserKit.Request<StringIncrementRequest>("INCRBY", "k", "-7").Delta, "INCRBY");
                Check.Equal(Int64.MinValue + 1, ParserKit.Request<StringIncrementRequest>("DECRBY", "k", "9223372036854775807").Delta, "DECRBY");
                Check.Equal(2.5, ParserKit.Request<StringIncrementFloatRequest>("INCRBYFLOAT", "k", "2.5").Delta, "INCRBYFLOAT");
                Check.True(Double.IsPositiveInfinity(ParserKit.Request<StringIncrementFloatRequest>("INCRBYFLOAT", "k", "inf").Delta), "INCRBYFLOAT inf parses (the engine refuses it)");

                StringLcsRequest lcs = ParserKit.Request<StringLcsRequest>("LCS", "a", "b");
                Check.Equal(LcsModeEnum.Sequence, lcs.Mode, "LCS sequence");
                Check.Equal(2, lcs.GetKeys().Count, "LCS keys");
                Check.Equal(LcsModeEnum.Length, ParserKit.Request<StringLcsRequest>("LCS", "a", "b", "len").Mode, "LCS LEN");
                lcs = ParserKit.Request<StringLcsRequest>("LCS", "a", "b", "IDX", "MINMATCHLEN", "-5", "WITHMATCHLEN");
                Check.Equal(LcsModeEnum.Indexes, lcs.Mode, "LCS IDX");
                Check.Equal(0L, lcs.MinMatchLength, "negative MINMATCHLEN is 0");
                Check.True(lcs.WithMatchLength, "WITHMATCHLEN");

                StringIncrementExRequest inc = ParserKit.Request<StringIncrementExRequest>("INCREX", "k");
                Check.False(inc.IsFloat, "INCREX integer by default");
                Check.Equal(1L, inc.IntegerDelta, "INCREX default delta");
                inc = ParserKit.Request<StringIncrementExRequest>("increx", "k", "byint", "-3", "lbound", "-10", "ubound", "10", "saturate", "ex", "100", "enx");
                Check.Equal(-3L, inc.IntegerDelta, "BYINT");
                Check.Equal(-10L, inc.IntegerLowerBound!.Value, "LBOUND");
                Check.Equal(10L, inc.IntegerUpperBound!.Value, "UBOUND");
                Check.True(inc.Saturate, "SATURATE");
                Check.True(inc.OnlyIfNoExpiry, "ENX");
                Check.Equal(ExpirationKindEnum.Seconds, inc.Expiration.Kind, "EX");
                inc = ParserKit.Request<StringIncrementExRequest>("INCREX", "k", "LBOUND", "1.5", "BYFLOAT", "0.25", "PERSIST");
                Check.True(inc.IsFloat, "BYFLOAT");
                Check.Equal(0.25, inc.FloatDelta, "float delta");
                Check.Equal(1.5, inc.FloatLowerBound!.Value, "float bounds follow the mode, wherever they appear");
                Check.Equal(ExpirationKindEnum.Persist, inc.Expiration.Kind, "PERSIST");

                StringDeleteIfRequest del = ParserKit.Request<StringDeleteIfRequest>("DELEX", "k");
                Check.Equal(StringConditionEnum.Always, del.Condition, "DELEX alone");
                del = ParserKit.Request<StringDeleteIfRequest>("DELEX", "k", "ifne", "v");
                Check.Equal(StringConditionEnum.IfNotEqual, del.Condition, "DELEX IFNE");
                Check.Equal("v", Encoding.UTF8.GetString(del.Comparand!), "DELEX comparand");
            }));

            cases.Add(ParserKit.Diff("T-PRS-STR-03", "SET, GETEX, SETEX, MSET, and MSETEX errors match Redis", async r =>
            {
                string k = r.Key("e");
                string[][] errors = new string[][]
                {
                    new string[] { "SET", k, "v", "NX", "XX" },
                    new string[] { "SET", k, "v", "XX", "NX" },
                    new string[] { "SET", k, "v", "IFEQ" },
                    new string[] { "SET", k, "v", "IFEQ", "a", "IFNE", "b" },
                    new string[] { "SET", k, "v", "XX", "IFEQ", "a" },
                    new string[] { "SET", k, "v", "IFEQ", "a", "NX" },
                    new string[] { "SET", k, "v", "IFDEQ", "zz", "FOO" },
                    new string[] { "SET", k, "v", "IFDEQ", "zz", "EX", "0" },
                    new string[] { "SET", k, "v", "IFDEQ", "zz", "EX", "abc" },
                    new string[] { "SET", k, "v", "EX" },
                    new string[] { "SET", k, "v", "EX", "10", "PX", "10" },
                    new string[] { "SET", k, "v", "EX", "0" },
                    new string[] { "SET", k, "v", "EX", "-1" },
                    new string[] { "SET", k, "v", "EX", "abc" },
                    new string[] { "SET", k, "v", "EX", "5", "EX", "abc" },
                    new string[] { "SET", k, "v", "PX", "9223372036854775807" },
                    new string[] { "SET", k, "v", "EX", "9223372036854775" },
                    new string[] { "SET", k, "v", "EX", "9223372036854776" },
                    new string[] { "SET", k, "v", "EXAT", "9223372036854776" },
                    new string[] { "SET", k, "v", "EXAT", "0" },
                    new string[] { "SET", k, "v", "PXAT", "-1" },
                    new string[] { "SET", k, "v", "KEEPTTL", "EX", "10" },
                    new string[] { "SET", k, "v", "EX", "10", "KEEPTTL" },
                    new string[] { "SET", k, "v", "PERSIST" },
                    new string[] { "SET", k, "v", "EX", "abc", "FOO" },
                    new string[] { "SET", k, "v", "EX", "0", "NX", "XX" },
                    new string[] { "GETEX", k, "PERSIST", "EX", "10" },
                    new string[] { "GETEX", k, "EX", "10", "PERSIST" },
                    new string[] { "GETEX", k, "KEEPTTL" },
                    new string[] { "GETEX", k, "NX" },
                    new string[] { "GETEX", k, "GET" },
                    new string[] { "GETEX", k, "EX" },
                    new string[] { "GETEX", k, "EX", "5", "PX", "6" },
                    new string[] { "SETEX", k, "0", "v" },
                    new string[] { "SETEX", k, "-5", "v" },
                    new string[] { "SETEX", k, "abc", "v" },
                    new string[] { "SETEX", k, "9223372036854776", "v" },
                    new string[] { "PSETEX", k, "0", "v" },
                    new string[] { "PSETEX", k, "9223372036854775807", "v" },
                    new string[] { "MSET", k, "1", k },
                    new string[] { "MSETNX", k, "1", k },
                    new string[] { "MSETEX", "3", k, "1" },
                    new string[] { "MSETEX", "0", k, "1" },
                    new string[] { "MSETEX", "-1", k, "1" },
                    new string[] { "MSETEX", "01", k, "1" },
                    new string[] { "MSETEX", "abc", k, "1" },
                    new string[] { "MSETEX", "2147483647", k, "1" },
                    new string[] { "MSETEX", "2147483648", k, "1" },
                    new string[] { "MSETEX", "2", k, "1", k },
                    new string[] { "MSETEX", "1", k, "1", k },
                    new string[] { "MSETEX", "1", k, "1", "NX", "XX" },
                    new string[] { "MSETEX", "1", k, "1", "EX" },
                    new string[] { "MSETEX", "1", k, "1", "EX", "0" },
                    new string[] { "MSETEX", "1", k, "1", "EX", "abc" },
                    new string[] { "MSETEX", "1", k, "1", "EX", "9223372036854775" },
                    new string[] { "MSETEX", "1", k, "1", "KEEPTTL", "EX", "5" },
                    new string[] { "MSETEX", "1", k, "1", "GET" },
                    new string[] { "MSETEX", "1", k, "1", "PERSIST" },
                    new string[] { "MSETEX", "1", k, "1", "IFEQ", "x" }
                };
                foreach (string[] a in errors) await r.SameError(a);
                Check.Equal("$-1\r\n", await r.Run("GET", k), "no error case wrote the key");
            }));

            cases.Add(ParserKit.Diff("T-PRS-STR-04", "Range, increment, LCS, INCREX, DELEX, and DIGEST errors match Redis", async r =>
            {
                string k = r.Key("e");
                string[][] errors = new string[][]
                {
                    new string[] { "GETRANGE", k, "a", "1" },
                    new string[] { "GETRANGE", k, "0", "b" },
                    new string[] { "SUBSTR", k, "0", "1.5" },
                    new string[] { "SETRANGE", k, "-1", "x" },
                    new string[] { "SETRANGE", k, "a", "x" },
                    new string[] { "INCRBY", k, "abc" },
                    new string[] { "INCRBY", k, "01" },
                    new string[] { "DECRBY", k, "abc" },
                    new string[] { "DECRBY", k, "-9223372036854775808" },
                    new string[] { "INCRBYFLOAT", k, "abc" },
                    new string[] { "INCRBYFLOAT", k, " 1" },
                    new string[] { "INCRBYFLOAT", k, "nan" },
                    new string[] { "INCRBYFLOAT", k, "1x" },
                    new string[] { "LCS", k, k, "LEN", "IDX" },
                    new string[] { "LCS", k, k, "FOO" },
                    new string[] { "LCS", k, k, "MINMATCHLEN" },
                    new string[] { "LCS", k, k, "MINMATCHLEN", "abc" },
                    new string[] { "LCS", k, k, "IDX", "FOO", "LEN" },
                    new string[] { "DELEX", k, "IFEQ" },
                    new string[] { "DELEX", k, "FOO" },
                    new string[] { "DELEX", k, "IFEQ", "a", "IFNE", "b" },
                    new string[] { "INCREX", k, "BYINT" },
                    new string[] { "INCREX", k, "BYINT", "abc" },
                    new string[] { "INCREX", k, "BYINT", "1.5" },
                    new string[] { "INCREX", k, "BYFLOAT", "abc" },
                    new string[] { "INCREX", k, "BYFLOAT", "nan" },
                    new string[] { "INCREX", k, "BYFLOAT", "inf" },
                    new string[] { "INCREX", k, "BYFLOAT", "-inf" },
                    new string[] { "INCREX", k, "BYINT", "1", "BYFLOAT", "2" },
                    new string[] { "INCREX", k, "BYINT", "1", "BYINT", "2" },
                    new string[] { "INCREX", k, "LBOUND", "abc" },
                    new string[] { "INCREX", k, "LBOUND", "1.5" },
                    new string[] { "INCREX", k, "UBOUND", "abc", "LBOUND", "abc" },
                    new string[] { "INCREX", k, "BYFLOAT", "1", "LBOUND", "abc" },
                    new string[] { "INCREX", k, "BYFLOAT", "1", "LBOUND", "nan" },
                    new string[] { "INCREX", k, "BYFLOAT", "1", "UBOUND", "x", "LBOUND", "5" },
                    new string[] { "INCREX", k, "LBOUND", "5", "UBOUND", "1" },
                    new string[] { "INCREX", k, "BYFLOAT", "1.5", "LBOUND", "5", "UBOUND", "1" },
                    new string[] { "INCREX", k, "BYFLOAT", "1", "LBOUND", "inf" },
                    new string[] { "INCREX", k, "BYFLOAT", "1", "UBOUND", "-inf" },
                    new string[] { "INCREX", k, "LBOUND", "1", "LBOUND", "2" },
                    new string[] { "INCREX", k, "SATURATE", "SATURATE" },
                    new string[] { "INCREX", k, "ENX" },
                    new string[] { "INCREX", k, "ENX", "ENX", "EX", "5" },
                    new string[] { "INCREX", k, "ENX", "BYINT", "abc" },
                    new string[] { "INCREX", k, "ENX", "LBOUND", "5", "UBOUND", "1" },
                    new string[] { "INCREX", k, "PERSIST", "ENX" },
                    new string[] { "INCREX", k, "ENX", "PERSIST" },
                    new string[] { "INCREX", k, "PERSIST", "PERSIST" },
                    new string[] { "INCREX", k, "KEEPTTL" },
                    new string[] { "INCREX", k, "EX" },
                    new string[] { "INCREX", k, "EX", "0" },
                    new string[] { "INCREX", k, "EX", "-1" },
                    new string[] { "INCREX", k, "EX", "abc" },
                    new string[] { "INCREX", k, "EX", "0", "ENX" },
                    new string[] { "INCREX", k, "EX", "0", "LBOUND", "x" },
                    new string[] { "INCREX", k, "EX", "abc", "LBOUND", "x" },
                    new string[] { "INCREX", k, "EX", "0", "BYINT", "abc" },
                    new string[] { "INCREX", k, "EX", "9223372036854775" },
                    new string[] { "INCREX", k, "EX", "5", "EX", "6" },
                    new string[] { "INCREX", k, "EX", "5", "PX", "6" },
                    new string[] { "INCREX", k, "FOO" },
                    new string[] { "INCREX", k, "EX", "0", "FOO" }
                };
                foreach (string[] a in errors) await r.SameError(a);
                Check.Equal("$-1\r\n", await r.Run("GET", k), "no error case wrote the key");
            }));

            cases.Add(ParserKit.Diff("T-PRS-STR-05", "Forms Redis accepts parse too", async r =>
            {
                string k = r.Key("a");
                string[][] accepted = new string[][]
                {
                    new string[] { "SET", k, "v", "NX", "NX" },
                    new string[] { "SET", k, "v", "XX", "XX" },
                    new string[] { "SET", k, "v", "GET", "GET" },
                    new string[] { "SET", k, "v", "KEEPTTL", "KEEPTTL" },
                    new string[] { "SET", k, "v", "EX", "10", "EX", "10" },
                    new string[] { "SET", k, "v", "EX", "abc", "EX", "5" },
                    new string[] { "SET", k, "v", "IFEQ", "a", "IFEQ", "b", "GET" },
                    new string[] { "SET", k, "v", "IFDNE", "0123456789abcdeg" },
                    new string[] { "SET", k, "v", "ifdeq", "0123456789ABCDEF" },
                    new string[] { "SET", k, "v", "ex", "10", "nx" },
                    new string[] { "SET", k, "v", "EXAT", "9223372036854775" },
                    new string[] { "SET", k, "v", "PXAT", "9223372036854775807" },
                    new string[] { "GETEX", k, "PERSIST", "PERSIST" },
                    new string[] { "GETEX", k, "EX", "5", "EX", "6" },
                    new string[] { "MSETEX", "1", k, "1", "NX", "NX" },
                    new string[] { "MSETEX", "1", k, "1", "EX", "5", "EX", "5" },
                    new string[] { "MSETEX", "1", k, "1", "EX", "5", "XX" },
                    new string[] { "DELEX", k, "ifeq", "a" },
                    new string[] { "DELEX", k, "IFDEQ", "zzzzzzzzzzzzzzzz" },
                    new string[] { "SETRANGE", r.Key("missing"), "536870912", "" },
                    new string[] { "LCS", k, k, "MINMATCHLEN", "-5", "IDX", "WITHMATCHLEN" }
                };
                foreach (string[] a in accepted) await r.SameAccept(a);
                await r.Run("DEL", k);
                await r.SameAccept("INCREX", k, "LBOUND", "1.5", "BYFLOAT", "1");
                await r.SameAccept("INCREX", k, "BYFLOAT", "1", "LBOUND", "-inf", "UBOUND", "inf");
                await r.SameAccept("INCREX", k, "BYFLOAT", "0x10");
                await r.Run("DEL", k);
                await r.SameAccept("INCREX", k, "byint", "1", "lbound", "0", "ubound", "10", "saturate", "ex", "100", "enx");
                await r.SameAccept("INCREX", k, "BYINT", "1", "LBOUND", "3", "UBOUND", "3");
            }));

            cases.Add(ParserKit.Diff("T-PRS-STR-06", "GET, SET, and multi-key replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("s");
                string k2 = r.Key("s2");
                byte[] v = Encoding.UTF8.GetBytes("v");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", k, k2);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, StringValueResult>(ParserKit.Parse("GET", k), new StringValueResult(), p), "GET", k);
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SET", k, "v"), new StringSetResult { Written = true }, p), "SET", k, "v");
                    await r.SameReply(p, ParserKit.Map<KeyRequest, StringValueResult>(ParserKit.Parse("GET", k), new StringValueResult { Value = v }, p), "GET", k);
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SET", k, "w", "NX"), new StringSetResult(), p), "SET", k, "w", "NX");
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SET", k, "v", "GET"), new StringSetResult { Written = true, OldValue = v }, p), "SET", k, "v", "GET");
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SET", k2, "v", "XX", "GET"), new StringSetResult(), p), "SET", k2, "v", "XX", "GET");
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SET", k, "v", "IFEQ", "zz"), new StringSetResult(), p), "SET", k, "v", "IFEQ", "zz");
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SETNX", k, "v"), new StringSetResult(), p), "SETNX", k, "v");
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("SETEX", k, "100", "v"), new StringSetResult { Written = true }, p), "SETEX", k, "100", "v");
                    await r.SameReply(p, ParserKit.Map<StringSetRequest, StringSetResult>(ParserKit.Parse("GETSET", k, "v"), new StringSetResult { Written = true, OldValue = v }, p), "GETSET", k, "v");
                    await r.SameReply(p, ParserKit.Map<StringGetExRequest, StringValueResult>(ParserKit.Parse("GETEX", k, "PERSIST"), new StringValueResult { Value = v }, p), "GETEX", k, "PERSIST");
                    List<byte[]?> values = new List<byte[]?> { v, null };
                    await r.SameReply(p, ParserKit.Map<KeysRequest, StringMultiGetResult>(ParserKit.Parse("MGET", k, k2), new StringMultiGetResult { Values = values }, p), "MGET", k, k2);
                    await r.SameReply(p, ParserKit.Map<StringMultiSetRequest, StringMultiSetResult>(ParserKit.Parse("MSET", k, "v"), new StringMultiSetResult { Written = true }, p), "MSET", k, "v");
                    await r.SameReply(p, ParserKit.Map<StringMultiSetRequest, StringMultiSetResult>(ParserKit.Parse("MSETNX", k, "v", k2, "v"), new StringMultiSetResult(), p), "MSETNX", k, "v", k2, "v");
                    await r.SameReply(p, ParserKit.Map<StringMultiSetRequest, StringMultiSetResult>(ParserKit.Parse("MSETEX", "1", k2, "v", "NX", "PX", "100000"), new StringMultiSetResult { Written = true }, p), "MSETEX", "1", k2, "v", "NX", "PX", "100000");
                    await r.SameReply(p, ParserKit.Map<KeyRequest, StringValueResult>(ParserKit.Parse("GETDEL", k2), new StringValueResult { Value = v }, p), "GETDEL", k2);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, CountResult>(ParserKit.Parse("STRLEN", k), new CountResult { Count = 1 }, p), "STRLEN", k);
                    await r.SameReply(p, ParserKit.Map<StringAppendRequest, CountResult>(ParserKit.Parse("APPEND", k, "w"), new CountResult { Count = 2 }, p), "APPEND", k, "w");
                    await r.SameReply(p, ParserKit.Map<StringGetRangeRequest, StringValueResult>(ParserKit.Parse("GETRANGE", k, "1", "1"), new StringValueResult { Value = Encoding.UTF8.GetBytes("w") }, p), "GETRANGE", k, "1", "1");
                    await r.SameReply(p, ParserKit.Map<StringGetRangeRequest, StringValueResult>(ParserKit.Parse("SUBSTR", k2, "0", "-1"), new StringValueResult(), p), "SUBSTR", k2, "0", "-1");
                    await r.SameReply(p, ParserKit.Map<StringSetRangeRequest, CountResult>(ParserKit.Parse("SETRANGE", k, "3", "x"), new CountResult { Count = 4 }, p), "SETRANGE", k, "3", "x");
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-STR-07", "Increment, LCS, DELEX, and DIGEST replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("n");
                string a = r.Key("lcs1");
                string b = r.Key("lcs2");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", k);
                    await r.SameReply(p, ParserKit.Map<StringIncrementRequest, StringIncrementResult>(ParserKit.Parse("INCR", k), new StringIncrementResult { Value = 1 }, p), "INCR", k);
                    await r.SameReply(p, ParserKit.Map<StringIncrementRequest, StringIncrementResult>(ParserKit.Parse("DECRBY", k, "5"), new StringIncrementResult { Value = -4 }, p), "DECRBY", k, "5");
                    await r.SameReply(p, ParserKit.Map<StringIncrementFloatRequest, StringIncrementFloatResult>(ParserKit.Parse("INCRBYFLOAT", k, "0.5"), new StringIncrementFloatResult { Value = -3.5, Text = Encoding.UTF8.GetBytes("-3.5") }, p), "INCRBYFLOAT", k, "0.5");
                    await r.Run("DEL", k);
                    await r.SameReply(p, ParserKit.Map<StringIncrementExRequest, StringIncrementExResult>(ParserKit.Parse("INCREX", k, "BYINT", "100", "UBOUND", "10", "SATURATE"), new StringIncrementExResult { IntegerValue = 10, IntegerApplied = 10 }, p), "INCREX", k, "BYINT", "100", "UBOUND", "10", "SATURATE");
                    await r.SameReply(p, ParserKit.Map<StringIncrementExRequest, StringIncrementExResult>(ParserKit.Parse("INCREX", k, "BYINT", "1", "UBOUND", "10"), new StringIncrementExResult { IntegerValue = 10, IntegerApplied = 0 }, p), "INCREX", k, "BYINT", "1", "UBOUND", "10");
                    StringIncrementExResult floatResult = new StringIncrementExResult { IsFloat = true, FloatValueText = Encoding.UTF8.GetBytes("12.5"), FloatAppliedText = Encoding.UTF8.GetBytes("2.5") };
                    await r.SameReply(p, ParserKit.Map<StringIncrementExRequest, StringIncrementExResult>(ParserKit.Parse("INCREX", k, "BYFLOAT", "2.5"), floatResult, p), "INCREX", k, "BYFLOAT", "2.5");

                    await r.Run("MSET", a, "ohmytext", b, "mynewtext");
                    StringLcsResult lcs = new StringLcsResult
                    {
                        Sequence = Encoding.UTF8.GetBytes("mytext"),
                        Length = 6,
                        Matches = new List<StringLcsMatch>
                        {
                            new StringLcsMatch { FirstStart = 4, FirstEnd = 7, SecondStart = 5, SecondEnd = 8, Length = 4 },
                            new StringLcsMatch { FirstStart = 2, FirstEnd = 3, SecondStart = 0, SecondEnd = 1, Length = 2 }
                        }
                    };
                    await r.SameReply(p, ParserKit.Map<StringLcsRequest, StringLcsResult>(ParserKit.Parse("LCS", a, b), lcs, p), "LCS", a, b);
                    await r.SameReply(p, ParserKit.Map<StringLcsRequest, StringLcsResult>(ParserKit.Parse("LCS", a, b, "LEN"), lcs, p), "LCS", a, b, "LEN");
                    await r.SameReply(p, ParserKit.Map<StringLcsRequest, StringLcsResult>(ParserKit.Parse("LCS", a, b, "IDX"), lcs, p), "LCS", a, b, "IDX");
                    await r.SameReply(p, ParserKit.Map<StringLcsRequest, StringLcsResult>(ParserKit.Parse("LCS", a, b, "IDX", "WITHMATCHLEN"), lcs, p), "LCS", a, b, "IDX", "WITHMATCHLEN");
                    await r.SameReply(p, ParserKit.Map<StringLcsRequest, StringLcsResult>(ParserKit.Parse("LCS", a, b, "IDX", "MINMATCHLEN", "10"), new StringLcsResult { Length = 6 }, p), "LCS", a, b, "IDX", "MINMATCHLEN", "10");

                    string raw = await r.Run("DIGEST", a);
                    string[] lines = raw.Split("\r\n");
                    Check.True(lines.Length >= 2 && lines[0] == "$16", "DIGEST is 16 characters: " + CommandReplyWire.Escape(raw));
                    await r.SameReply(p, ParserKit.Map<KeyRequest, StringDigestResult>(ParserKit.Parse("DIGEST", a), new StringDigestResult { Digest = lines[1] }, p), "DIGEST", a);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, StringDigestResult>(ParserKit.Parse("DIGEST", k + "missing"), new StringDigestResult(), p), "DIGEST", k + "missing");
                    await r.SameReply(p, ParserKit.Map<StringDeleteIfRequest, CountResult>(ParserKit.Parse("DELEX", a, "IFEQ", "nope"), new CountResult(), p), "DELEX", a, "IFEQ", "nope");
                    await r.SameReply(p, ParserKit.Map<StringDeleteIfRequest, CountResult>(ParserKit.Parse("DELEX", a, "IFDEQ", lines[1]), new CountResult { Count = 1 }, p), "DELEX", a, "IFDEQ", lines[1]);
                }
            }));
            cases.Add(ParserKit.Diff("T-PRS-STR-08", "Digest-length, DELEX condition, and GETEX expiry errors are deferred to an existing string, as in Redis", async r =>
            {
                string k = r.Key("d");
                string[][] deferred = new string[][]
                {
                    new string[] { "SET", k, "v", "IFDEQ", "abc" },
                    new string[] { "SET", k, "v", "IFDNE", "zzzzzzzzzzzzzzzzz" },
                    new string[] { "GETEX", k, "EX", "0" },
                    new string[] { "GETEX", k, "EX", "abc" },
                    new string[] { "GETEX", k, "PXAT", "0" },
                    new string[] { "GETEX", k, "EX", "9223372036854776" },
                    new string[] { "DELEX", k, "FOO", "bar" },
                    new string[] { "DELEX", k, "IFDEQ", "zz" },
                    new string[] { "DELEX", k, "IFDNE", "" }
                };
                await r.Run("DEL", k);
                foreach (string[] a in deferred) await r.SameAccept(a);
                await r.Run("SET", k, "v");
                foreach (string[] a in deferred)
                {
                    string redis = await r.Run(a);
                    Check.True(redis.StartsWith("-", StringComparison.Ordinal), "Redis refuses '" + String.Join(" ", a) + "' on a string");
                    DataTypeRequest request = ParserKit.Parse(a).Request;
                    StringSetRequest? set = request as StringSetRequest;
                    StringDeleteIfRequest? del = request as StringDeleteIfRequest;
                    StringGetExRequest? getex = request as StringGetExRequest;
                    string? mine = set != null ? set.ConditionError : (del != null ? del.ConditionError : (getex != null ? getex.ExpirationError : null));
                    Check.Equal(redis.Substring(1).TrimEnd('\r', '\n'), mine, "deferred error for '" + String.Join(" ", a) + "'");
                }
                Check.Equal(StringConditionEnum.IfEqual, ParserKit.Request<StringDeleteIfRequest>("DELEX", k, "FOO", "bar").Condition, "an unknown DELEX condition never deletes");
                Check.True(ParserKit.Request<StringSetRequest>("SET", k, "v", "IFDEQ", "0123456789abcdef").ConditionError == null, "a 16-character digest is fine");
                Check.True(ParserKit.Request<StringSetRequest>("SET", k, "v", "IFEQ", "abc").ConditionError == null, "IFEQ has no deferred error");
                StringGetExRequest bad = ParserKit.Request<StringGetExRequest>("GETEX", k, "EX", "0");
                Check.Equal(ExpirationKindEnum.None, bad.Expiration.Kind, "an invalid GETEX expiry sets nothing");
                Check.True(ParserKit.Request<StringGetExRequest>("GETEX", k, "EX", "5").ExpirationError == null, "a valid GETEX expiry");
            }));
        }
    }
}
