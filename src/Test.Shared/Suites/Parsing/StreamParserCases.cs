namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Reflection;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-XST: streams and consumer groups (<c>XADD</c> through <c>XINFO</c>).
    /// </summary>
    internal static class StreamParserCases
    {
        private static readonly ReplyProtocolEnum[] _Protocols = new ReplyProtocolEnum[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 };

        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-XST-01", "XADD, XTRIM, XRANGE, XDEL, XDELEX, and XSETID build their requests", () =>
            {
                StreamAddRequest add = ParserKit.Request<StreamAddRequest>("xadd", "k", "*", "f", "v");
                Check.Equal("k", add.Key, "key");
                Check.Equal(StreamIdModeEnum.Auto, add.IdMode, "auto id");
                Check.Equal(2, add.Fields.Count, "fields");
                Check.True(add.Trim == null, "no trim");
                Check.Equal(StreamReferencePolicyEnum.KeepRef, add.Policy, "default policy");

                add = ParserKit.Request<StreamAddRequest>("XADD", "k", "nomkstream", "acked", "minid", "~", "5", "limit", "7", "5-*", "a", "1", "b", "2");
                Check.True(add.NoMakeStream, "nomkstream");
                Check.Equal(StreamReferencePolicyEnum.Acked, add.Policy, "policy");
                Check.NotNull(add.Trim, "trim");
                Check.Equal(StreamTrimStrategyEnum.MinId, add.Trim!.Strategy, "minid");
                Check.True(add.Trim.Approximate, "approximate");
                Check.Equal("5-0", add.Trim.MinId.ToString(), "minid value");
                Check.Equal(7L, add.Trim.Limit, "limit");
                Check.Equal(StreamIdModeEnum.AutoSequence, add.IdMode, "ms-*");
                Check.Equal(5UL, add.Id.Ms, "ms");
                Check.Equal(4, add.Fields.Count, "two pairs");

                add = ParserKit.Request<StreamAddRequest>("XADD", "k", "MAXLEN", "=", "10", "DELREF", "7", "f", "v");
                Check.Equal(StreamTrimStrategyEnum.MaxLength, add.Trim!.Strategy, "maxlen");
                Check.False(add.Trim.Approximate, "exact");
                Check.Equal(10L, add.Trim.MaxLength, "maxlen value");
                Check.True(add.Trim.Limit == null, "no limit");
                Check.Equal(StreamReferencePolicyEnum.DelRef, add.Policy, "delref");
                Check.Equal(StreamIdModeEnum.Explicit, add.IdMode, "explicit");
                Check.Equal("7-0", add.Id.ToString(), "missing sequence is 0");
                Check.Equal(StreamIdModeEnum.AutoSequence, ParserKit.Request<StreamAddRequest>("XADD", "k", "0-*", "f", "v").IdMode, "0-* is allowed");

                StreamTrimRequest trim = ParserKit.Request<StreamTrimRequest>("XTRIM", "k", "MAXLEN", "~", "3", "LIMIT", "0", "ACKED");
                Check.Equal(StreamTrimStrategyEnum.MaxLength, trim.Trim.Strategy, "xtrim maxlen");
                Check.Equal(3L, trim.Trim.MaxLength, "xtrim threshold");
                Check.Equal(0L, trim.Trim.Limit, "xtrim limit");
                Check.Equal(StreamReferencePolicyEnum.Acked, trim.Policy, "xtrim policy");

                StreamRangeRequest range = ParserKit.Request<StreamRangeRequest>("XRANGE", "k", "-", "+");
                Check.Equal(StreamId.Min, range.Start, "- is min");
                Check.Equal(StreamId.Max, range.End, "+ is max");
                Check.True(range.Count == null && !range.Reverse, "no count, forward");
                range = ParserKit.Request<StreamRangeRequest>("XRANGE", "k", "(1", "(2", "COUNT", "-3");
                Check.Equal("1-1", range.Start.ToString(), "exclusive start increments");
                Check.Equal("2-18446744073709551614", range.End.ToString(), "exclusive end decrements from ms-max");
                Check.Equal(0L, range.Count, "negative count is 0");
                range = ParserKit.Request<StreamRangeRequest>("XREVRANGE", "k", "(5-0", "3", "COUNT", "2");
                Check.True(range.Reverse, "reverse");
                Check.Equal("4-18446744073709551615", range.End.ToString(), "XREVRANGE end is the first argument");
                Check.Equal("3-0", range.Start.ToString(), "XREVRANGE start is the second argument");

                Check.Equal(2, ParserKit.Request<StreamIdsRequest>("XDEL", "k", "1", "2-3").Ids.Count, "xdel ids");
                StreamDeleteExRequest dex = ParserKit.Request<StreamDeleteExRequest>("XDELEX", "k", "IDS", "1", "1-1", "DELREF");
                Check.Equal(StreamReferencePolicyEnum.DelRef, dex.Policy, "xdelex policy after ids");
                Check.Equal(1, dex.Ids.Count, "xdelex ids");
                Check.Equal(1, ParserKit.Request<StreamDeleteExRequest>("XDELEX", "k", "IDS", "2", "1", "2", "IDS", "1", "3").Ids.Count, "the last IDS wins");

                StreamSetIdRequest set = ParserKit.Request<StreamSetIdRequest>("XSETID", "k", "5", "ENTRIESADDED", "9", "MAXDELETEDID", "4-1");
                Check.Equal("5-0", set.LastId.ToString(), "last id");
                Check.Equal(9L, set.EntriesAdded, "entries added");
                Check.Equal("4-1", set.MaxDeletedId!.Value.ToString(), "max deleted");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-XST-02", "XREAD and XREADGROUP build their requests; BLOCK is milliseconds", () =>
            {
                DataTypeCommand cmd = ParserKit.Parse("XREAD", "COUNT", "5", "MAXCOUNT", "7", "MAXSIZE", "100", "BLOCK", "1500", "STREAMS", "a", "b", "c", "$", "+", "3");
                StreamReadRequest read = (StreamReadRequest)cmd.Request;
                Check.Equal(1.5, cmd.BlockTimeoutSeconds, "block in seconds");
                Check.Equal(5L, read.Count, "count");
                Check.Equal(7L, read.MaxCount, "maxcount");
                Check.Equal(100L, read.MaxSize, "maxsize");
                Check.Equal(3, read.Positions.Count, "positions");
                Check.Equal(StreamReadStartKindEnum.NewEntries, read.Positions[0].Kind, "$");
                Check.Equal(StreamReadStartKindEnum.LastEntry, read.Positions[1].Kind, "+");
                Check.Equal(StreamReadStartKindEnum.Id, read.Positions[2].Kind, "id");
                Check.Equal("3-0", read.Positions[2].Id.ToString(), "id value");
                Check.Equal(3, cmd.Keys.Count, "keys");
                Check.True(ParserKit.Parse("XREAD", "STREAMS", "a", "0").BlockTimeoutSeconds == null, "no BLOCK, not blocking");
                Check.Equal(0.0, ParserKit.Parse("XREAD", "BLOCK", "0", "STREAMS", "a", "0").BlockTimeoutSeconds, "BLOCK 0 is forever");
                Check.True(((StreamReadRequest)ParserKit.Parse("XREAD", "COUNT", "0", "STREAMS", "a", "0").Request).Count == null, "COUNT 0 is no limit");

                DataTypeCommand grp = ParserKit.Parse("XREADGROUP", "GROUP", "g", "c", "BLOCK", "10", "CLAIM", "0", "NOACK", "STREAMS", "a", "b", ">", "0-5");
                StreamReadGroupRequest rg = (StreamReadGroupRequest)grp.Request;
                Check.Equal("g", Encoding.UTF8.GetString(rg.Group), "group");
                Check.Equal("c", Encoding.UTF8.GetString(rg.Consumer), "consumer");
                Check.Equal(0.01, grp.BlockTimeoutSeconds, "block");
                Check.Equal(0L, rg.ClaimMinIdleMs, "claim");
                Check.True(rg.NoAck, "noack");
                Check.Equal(StreamReadStartKindEnum.Undelivered, rg.Positions[0].Kind, ">");
                Check.Equal(StreamReadStartKindEnum.Id, rg.Positions[1].Kind, "history");
                Check.Equal(2, grp.Keys.Count, "keys");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-XST-03", "A blocking XREAD resolves $ and + to the engine's ids after its try", () =>
            {
                StreamReadResult canned = new StreamReadResult();
                canned.ResolvedIds.Add(new StreamId(7, 1));
                canned.ResolvedIds.Add(new StreamId(8, 2));
                canned.ResolvedIds.Add(new StreamId(9, 3));
                IDataTypeEngine engine = ReadOnlyEngine.Create(canned);
                DataTypeContext context = new DataTypeContext(new DataTypeContainer("c", "c", 15));

                DataTypeCommand blocking = ParserKit.Parse("XREAD", "BLOCK", "100", "STREAMS", "a", "b", "c", "$", "+", "5");
                CommandReply reply = blocking.ExecuteAsync(engine, context).GetAwaiter().GetResult();
                Check.True(blocking.IsBlockingMiss(reply), "nothing served is a blocking miss");
                StreamReadRequest r = (StreamReadRequest)blocking.Request;
                Check.Equal(StreamReadStartKindEnum.Id, r.Positions[0].Kind, "$ resolved");
                Check.Equal("7-1", r.Positions[0].Id.ToString(), "$ id");
                Check.Equal(StreamReadStartKindEnum.Id, r.Positions[1].Kind, "+ resolved");
                Check.Equal("8-2", r.Positions[1].Id.ToString(), "+ id");
                Check.Equal("5-0", r.Positions[2].Id.ToString(), "explicit id unchanged");

                DataTypeCommand plain = ParserKit.Parse("XREAD", "STREAMS", "a", "$");
                plain.ExecuteAsync(engine, context).GetAwaiter().GetResult();
                Check.Equal(StreamReadStartKindEnum.NewEntries, ((StreamReadRequest)plain.Request).Positions[0].Kind, "non-blocking read keeps $");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-XST-04", "Group, acknowledge, pending, claim, and info requests", () =>
            {
                StreamGroupCreateRequest create = ParserKit.Request<StreamGroupCreateRequest>("XGROUP", "create", "k", "g", "$", "MKSTREAM", "ENTRIESREAD", "-1");
                Check.Equal("k", create.Key, "key");
                Check.Equal(StreamReadStartKindEnum.NewEntries, create.StartKind, "$");
                Check.True(create.MakeStream, "mkstream");
                Check.Equal(-1L, create.EntriesRead, "entries read");
                StreamGroupSetIdRequest setid = ParserKit.Request<StreamGroupSetIdRequest>("XGROUP", "SETID", "k", "g", "3-4");
                Check.Equal(StreamReadStartKindEnum.Id, setid.StartKind, "id");
                Check.Equal("3-4", setid.StartId.ToString(), "id value");
                Check.Equal("g", Encoding.UTF8.GetString(ParserKit.Request<StreamGroupRequest>("XGROUP", "DESTROY", "k", "g").Group), "destroy");
                Check.Equal("c", Encoding.UTF8.GetString(ParserKit.Request<StreamConsumerRequest>("XGROUP", "CREATECONSUMER", "k", "g", "c").Consumer), "createconsumer");
                Check.Equal("k", ParserKit.Request<StreamConsumerRequest>("XGROUP", "DELCONSUMER", "k", "g", "c").Key, "delconsumer");

                Check.Equal(2, ParserKit.Request<StreamAcknowledgeRequest>("XACK", "k", "g", "1", "2").Ids.Count, "xack");
                StreamAcknowledgeDeleteRequest ackdel = ParserKit.Request<StreamAcknowledgeDeleteRequest>("XACKDEL", "k", "g", "ACKED", "IDS", "1", "1");
                Check.Equal(StreamReferencePolicyEnum.Acked, ackdel.Policy, "xackdel policy");
                StreamNegativeAcknowledgeRequest nack = ParserKit.Request<StreamNegativeAcknowledgeRequest>("XNACK", "k", "g", "fatal", "IDS", "2", "1", "2", "RETRYCOUNT", "4", "FORCE");
                Check.Equal(StreamNackModeEnum.Fatal, nack.Mode, "mode");
                Check.Equal(2, nack.Ids.Count, "ids");
                Check.Equal(4L, nack.RetryCount, "retry");
                Check.True(nack.Force, "force");

                Check.Equal("g", Encoding.UTF8.GetString(ParserKit.Request<StreamGroupRequest>("XPENDING", "k", "g").Group), "summary");
                StreamPendingRangeRequest pr = ParserKit.Request<StreamPendingRangeRequest>("XPENDING", "k", "g", "IDLE", "50", "(1-1", "+", "-4", "c");
                Check.Equal(50L, pr.MinIdleMs, "idle");
                Check.Equal("1-2", pr.Start.ToString(), "exclusive start");
                Check.Equal(0L, pr.Count, "negative count is 0");
                Check.Equal("c", Encoding.UTF8.GetString(pr.Consumer!), "consumer");
                Check.True(ParserKit.Request<StreamPendingRangeRequest>("XPENDING", "k", "g", "-", "+", "5").Consumer == null, "no consumer");

                StreamClaimRequest claim = ParserKit.Request<StreamClaimRequest>("XCLAIM", "k", "g", "c", "-5", "1", "2-2", "IDLE", "10", "TIME", "20", "RETRYCOUNT", "3", "FORCE", "JUSTID", "LASTID", "9");
                Check.Equal(0L, claim.MinIdleMs, "negative min-idle is 0");
                Check.Equal(2, claim.Ids.Count, "ids");
                Check.True(claim.IdleMs == null && claim.TimeUnixMs == 20, "the later of IDLE and TIME wins");
                Check.Equal(3L, claim.RetryCount, "retry");
                Check.True(claim.Force && claim.JustId, "flags");
                Check.Equal("9-0", claim.LastId!.Value.ToString(), "lastid");

                StreamAutoClaimRequest auto = ParserKit.Request<StreamAutoClaimRequest>("XAUTOCLAIM", "k", "g", "c", "5", "(0-1", "COUNT", "3", "JUSTID");
                Check.Equal("0-2", auto.Start.ToString(), "exclusive start");
                Check.Equal(3L, auto.Count, "count");
                Check.True(auto.JustId, "justid");
                Check.Equal(100L, ParserKit.Request<StreamAutoClaimRequest>("XAUTOCLAIM", "k", "g", "c", "5", "-").Count, "default count");

                StreamInfoRequest info = ParserKit.Request<StreamInfoRequest>("XINFO", "STREAM", "k");
                Check.False(info.Full, "summary");
                info = ParserKit.Request<StreamInfoRequest>("XINFO", "stream", "k", "full", "count", "-1");
                Check.True(info.Full, "full");
                Check.Equal(10L, info.Count, "negative count is the default");
                Check.Equal(0L, ParserKit.Request<StreamInfoRequest>("XINFO", "STREAM", "k", "FULL", "COUNT", "0").Count, "0 is all");
                Check.Equal("k", ParserKit.Request<KeyRequest>("XINFO", "GROUPS", "k").Key, "groups");
                Check.Equal("k", ParserKit.Request<StreamGroupRequest>("XINFO", "CONSUMERS", "k", "g").Key, "consumers");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-XST-05", "Documented deviations: IDMP is refused, and argument errors come before key and group checks", () =>
            {
                ParserKit.Error("ERR IDMP and IDMPAUTO are not supported", "XADD", "k", "IDMP", "p", "i", "*", "f", "v");
                ParserKit.Error("ERR IDMP and IDMPAUTO are not supported", "XADD", "k", "IDMPAUTO", "p", "*", "f", "v");
                ParserKit.Error("ERR IDMP and IDMPAUTO are not supported", "XADD", "k", "IDMP", "p", "*", "f", "v");
                ParserKit.Error("ERR syntax error", "XTRIM", "k", "MAXLEN", "1", "IDMP", "a", "b");
                ParserKit.Error("ERR Invalid stream ID specified as stream command argument", "XGROUP", "CREATE", "nokey", "g", "abc");
                ParserKit.Error("ERR Invalid stream ID specified as stream command argument", "XACK", "nokey", "g", "abc");
                ParserKit.Error("ERR unknown subcommand or wrong number of arguments for 'STREAM'. Try XINFO HELP.", "XINFO", "STREAM", "nokey", "FULL", "x");
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-06", "XADD and XTRIM argument errors match Redis", async r =>
            {
                string k = r.Key("s");
                await Setup(r, k);
                string[][] errors = new string[][]
                {
                    new[] { "XADD", k, "MAXLEN", "-1", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "abc", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "~", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "9223372036854775808", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "5", "MINID", "3", "*", "f", "v" },
                    new[] { "XADD", k, "MINID", "5", "MAXLEN", "3", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "5", "MAXLEN", "3", "*", "f", "v" },
                    new[] { "XADD", k, "MINID", "abc", "*", "f", "v" },
                    new[] { "XADD", k, "MINID", "5-*", "*", "f", "v" },
                    new[] { "XADD", k, "LIMIT", "5", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "5", "LIMIT", "5", "*", "f", "v" },
                    new[] { "XADD", k, "LIMIT", "5", "MAXLEN", "5", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "~", "5", "LIMIT", "-1", "*", "f", "v" },
                    new[] { "XADD", k, "MAXLEN", "~", "5", "LIMIT", "x", "*", "f", "v" },
                    new[] { "XADD", k, "*", "f" },
                    new[] { "XADD", k, "*", "f", "v", "g" },
                    new[] { "XADD", k, "MAXLEN", "1", "2", "3" },
                    new[] { "XADD", k, "NOMKSTREAM", "MAXLEN", "1", "LIMIT", "2" },
                    new[] { "XADD", k, "0-0", "f", "v" },
                    new[] { "XADD", k, "0", "f", "v" },
                    new[] { "XADD", k, "abc", "f", "v" },
                    new[] { "XADD", k, "1-2-3", "f", "v" },
                    new[] { "XADD", k, "-", "f", "v" },
                    new[] { "XADD", k, "1-18446744073709551616", "f", "v" },
                    new[] { "XADD", k, "KEEPREF", "DELREF", "*", "f", "v" },
                    new[] { "XADD", k, "ACKED", "ACKED", "*", "f", "v" },
                    new[] { "XADD", k, "0-0", "f" },
                    new[] { "XTRIM", k, "foo" },
                    new[] { "XTRIM", k, "MAXLEN", "1", "foo" },
                    new[] { "XTRIM", k, "MAXLEN", "1", "KEEPREF", "DELREF" },
                    new[] { "XTRIM", k, "LIMIT", "5", "KEEPREF" },
                    new[] { "XTRIM", k, "NOMKSTREAM", "MAXLEN", "1" },
                    new[] { "XTRIM", k, "*", "MAXLEN", "1" },
                    new[] { "XTRIM", k, "MAXLEN", "1", "IDMP", "a", "b" },
                    new[] { "XTRIM", k, "MINID", "x" },
                    new[] { "XTRIM", k, "MAXLEN", "1", "LIMIT", "1" }
                };
                foreach (string[] e in errors) await r.SameError(e);
                await r.SameAccept("XADD", k, "NOMKSTREAM", "NOMKSTREAM", "MAXLEN", "=", "5", "*", "f", "v");
                await r.SameAccept("XADD", k, "keepref", "minid", "~", "0", "limit", "1", "*", "f", "v");
                await r.SameAccept("XTRIM", k, "KEEPREF", "MAXLEN", "~", "100", "LIMIT", "3");
                await r.SameAccept("XTRIM", k, "MINID", "=", "0");
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-07", "XRANGE, XDEL, XDELEX, XSETID, and XLEN argument errors match Redis", async r =>
            {
                string k = r.Key("s");
                string missing = r.Key("missing");
                await Setup(r, k);
                string[][] errors = new string[][]
                {
                    new[] { "XRANGE", k, "-", "+", "COUNT" },
                    new[] { "XRANGE", k, "-", "+", "COUNT", "x" },
                    new[] { "XRANGE", k, "-", "+", "FOO", "1" },
                    new[] { "XRANGE", k, "-", "+", "COUNT", "1", "extra" },
                    new[] { "XRANGE", k, "abc", "+" },
                    new[] { "XRANGE", k, "-", "abc" },
                    new[] { "XRANGE", k, "(-", "+" },
                    new[] { "XRANGE", k, "-", "(+" },
                    new[] { "XRANGE", k, "(", "+" },
                    new[] { "XRANGE", k, "1-*", "+" },
                    new[] { "XRANGE", k, "(18446744073709551615-18446744073709551615", "+" },
                    new[] { "XRANGE", k, "-", "(0-0" },
                    new[] { "XRANGE", k, "abc", "+", "FOO" },
                    new[] { "XRANGE", k, "-", "+", "COUNT", "x", "FOO" },
                    new[] { "XRANGE", missing, "abc", "+" },
                    new[] { "XREVRANGE", k, "(-", "+" },
                    new[] { "XREVRANGE", k, "-", "(18446744073709551615-18446744073709551615" },
                    new[] { "XREVRANGE", k, "(0-0", "-" },
                    new[] { "XLEN", k, "x" },
                    new[] { "XDEL", k, "abc" },
                    new[] { "XDEL", k, "1-1", "abc" },
                    new[] { "XDEL", k, "-" },
                    new[] { "XDEL", k, "5-*" },
                    new[] { "XDELEX", k, "IDS", "2", "1-1" },
                    new[] { "XDELEX", k, "IDS", "1", "1-1", "2-2" },
                    new[] { "XDELEX", k, "IDS", "0", "1-1" },
                    new[] { "XDELEX", k, "IDS", "-1", "1-1" },
                    new[] { "XDELEX", k, "IDS", "x", "1-1" },
                    new[] { "XDELEX", k, "IDS", "9223372036854775808", "1" },
                    new[] { "XDELEX", k, "IDS", "999999999999", "1" },
                    new[] { "XDELEX", k, "FOO", "1", "1-1" },
                    new[] { "XDELEX", k, "KEEPREF", "IDS", "1", "x" },
                    new[] { "XDELEX", k, "KEEPREF", "ACKED", "IDS", "1", "1" },
                    new[] { "XDELEX", k, "IDS", "1", "abc", "1" },
                    new[] { "XDELEX", k, "IDS", "1", "abc", "KEEPREF", "KEEPREF" },
                    new[] { "XDELEX", k, "IDS", "1", "1", "IDS" },
                    new[] { "XDELEX", k, "KEEPREF", "IDS", "x" },
                    new[] { "XDELEX", k, "KEEPREF", "IDS", "1" },
                    new[] { "XDELEX", k, "IDS", "1", "*" },
                    new[] { "XSETID", k, "abc" },
                    new[] { "XSETID", k, "-" },
                    new[] { "XSETID", k, "5-*" },
                    new[] { "XSETID", k, "5", "FOO" },
                    new[] { "XSETID", k, "5", "ENTRIESADDED" },
                    new[] { "XSETID", k, "5", "ENTRIESADDED", "x" },
                    new[] { "XSETID", k, "5", "ENTRIESADDED", "-1" },
                    new[] { "XSETID", k, "5", "MAXDELETEDID", "x" },
                    new[] { "XSETID", missing, "5", "MAXDELETEDID", "6" },
                    new[] { "XSETID", missing, "5", "ENTRIESADDED", "1", "MAXDELETEDID", "6" }
                };
                foreach (string[] e in errors) await r.SameError(e);
                await r.SameAccept("XRANGE", k, "-", "+", "count", "1", "COUNT", "2");
                await r.SameAccept("XRANGE", k, "(1", "(2");
                await r.SameAccept("XREVRANGE", k, "(18446744073709551615-18446744073709551615", "-");
                await r.SameAccept("XDELEX", k, "ids", "1", "9-9", "IDS", "1", "9-8", "acked");
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-08", "XREAD and XREADGROUP argument errors match Redis", async r =>
            {
                string k = r.Key("s");
                string j = r.Key("j");
                await Setup(r, k);
                string[][] errors = new string[][]
                {
                    new[] { "XREAD", "STREAMS", k, j, "0" },
                    new[] { "XREAD", "COUNT", "x", "STREAMS", k, "0" },
                    new[] { "XREAD", "BLOCK", "x", "STREAMS", k, "0" },
                    new[] { "XREAD", "BLOCK", "-1", "STREAMS", k, "0" },
                    new[] { "XREAD", "BLOCK", "1.5", "STREAMS", k, "0" },
                    new[] { "XREAD", "BLOCK", "1e3", "STREAMS", k, "0" },
                    new[] { "XREAD", "BLOCK", "9223372036854775807", "STREAMS", k, "0" },
                    new[] { "XREAD", "BLOCK", "10", "STREAMS", k, "abc" },
                    new[] { "XREAD", "FOO", "STREAMS", k, "0" },
                    new[] { "XREAD", "COUNT", "1", k, "0" },
                    new[] { "XREAD", "COUNT", "1", "STREAMS" },
                    new[] { "XREAD", "STREAMS", k, "abc" },
                    new[] { "XREAD", "STREAMS", k, ">" },
                    new[] { "XREAD", "STREAMS", k, "-" },
                    new[] { "XREAD", "STREAMS", k, "(0" },
                    new[] { "XREAD", "STREAMS", k, "5-*" },
                    new[] { "XREAD", "STREAMS", k, "0", "COUNT", "1" },
                    new[] { "XREAD", "MAXCOUNT", "x", "STREAMS", k, "0" },
                    new[] { "XREAD", "MAXCOUNT", "0", "STREAMS", k, "0" },
                    new[] { "XREAD", "MAXCOUNT", "-1", "STREAMS", k, "0" },
                    new[] { "XREAD", "MAXSIZE", "0", "STREAMS", k, "0" },
                    new[] { "XREAD", "MAXSIZE", "x", "STREAMS", k, "0" },
                    new[] { "XREAD", "NOACK", "STREAMS", k, "0" },
                    new[] { "XREAD", "CLAIM", "5", "STREAMS", k, "0" },
                    new[] { "XREAD", "GROUP", "g", "c", "STREAMS", k, "0" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, j, ">" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", k, ">" },
                    new[] { "XREADGROUP", "COUNT", "1", "COUNT", "1", "STREAMS", k, ">" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "CLAIM", "x", "STREAMS", k, ">" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "CLAIM", "-1", "STREAMS", k, ">" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "CLAIM", "9223372036854775808", "STREAMS", k, ">" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, "$" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, "+" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, "abc" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, "(0" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "BLOCK", "x", "STREAMS", k, ">" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "FOO", "STREAMS", k, "0" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "MAXCOUNT", "0", "STREAMS", k, "0" },
                    new[] { "XREADGROUP", "GROUP", "g", "c", "MAXSIZE", "-1", "STREAMS", k, "0" }
                };
                foreach (string[] e in errors) await r.SameError(e);
                await r.SameAccept("XREAD", "COUNT", "-5", "COUNT", "0", "STREAMS", k, "0");
                await r.SameAccept("XREAD", "count", "1", "maxcount", "1", "maxsize", "1", "streams", k, k, "0", "+");
                await r.SameAccept("XREAD", "STREAMS", k, "$");
                await r.SameAccept("XREADGROUP", "GROUP", "g", "c", "NOACK", "NOACK", "CLAIM", "0", "STREAMS", k, "0");
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-09", "XGROUP and XINFO subcommand errors and HELP match Redis", async r =>
            {
                string k = r.Key("s");
                await Setup(r, k);
                string[][] errors = new string[][]
                {
                    new[] { "XGROUP" },
                    new[] { "XGROUP", "FOO" },
                    new[] { "XGROUP", "foo", "a", "b" },
                    new[] { "XGROUP", "HELP", "x" },
                    new[] { "XGROUP", "CREATE", k },
                    new[] { "XGROUP", "CREATE", k, "g" },
                    new[] { "XGROUP", "CREATE", k, "g2", "$", "FOO" },
                    new[] { "XGROUP", "create", k, "g2", "$", "foo" },
                    new[] { "XGROUP", "CREATE", k, "g2", "$", "MKSTREAM", "FOO" },
                    new[] { "XGROUP", "CREATE", k, "g2", "$", "ENTRIESREAD" },
                    new[] { "XGROUP", "CREATE", k, "g2", "$", "ENTRIESREAD", "x" },
                    new[] { "XGROUP", "CREATE", k, "g2", "$", "ENTRIESREAD", "-2" },
                    new[] { "XGROUP", "CREATE", k, "g2", "0", "ENTRIESREAD", "-1", "ENTRIESREAD", "3" },
                    new[] { "XGROUP", "CREATE", k, "g2", "+" },
                    new[] { "XGROUP", "CREATE", k, "g2", "5-*" },
                    new[] { "XGROUP", "CREATE", k, "g2", "abc" },
                    new[] { "XGROUP", "SETID", k, "g" },
                    new[] { "XGROUP", "SETID", k, "g", "abc" },
                    new[] { "XGROUP", "SETID", k, "g", "$", "MKSTREAM" },
                    new[] { "XGROUP", "SETID", k, "g", "$", "ENTRIESREAD", "1", "ENTRIESREAD", "2" },
                    new[] { "XGROUP", "SETID", k, "g", "$", "ENTRIESREAD", "-5" },
                    new[] { "XGROUP", "DESTROY", k },
                    new[] { "XGROUP", "DESTROY", k, "g", "x" },
                    new[] { "XGROUP", "CREATECONSUMER", k, "g" },
                    new[] { "XGROUP", "DELCONSUMER", k, "g", "c", "x" },
                    new[] { "XINFO" },
                    new[] { "XINFO", "FOO" },
                    new[] { "XINFO", "HELP", "x" },
                    new[] { "XINFO", "STREAM" },
                    new[] { "XINFO", "STREAM", k, "x" },
                    new[] { "XINFO", "stream", k, "foo" },
                    new[] { "XINFO", "STREAM", k, "FULL", "x" },
                    new[] { "XINFO", "STREAM", k, "FULL", "COUNT" },
                    new[] { "XINFO", "STREAM", k, "FULL", "COUNT", "x" },
                    new[] { "XINFO", "STREAM", k, "FULL", "COUNT", "1", "x" },
                    new[] { "XINFO", "STREAM", k, "COUNT", "1" },
                    new[] { "XINFO", "GROUPS" },
                    new[] { "XINFO", "GROUPS", k, "x" },
                    new[] { "XINFO", "CONSUMERS", k }
                };
                foreach (string[] e in errors) await r.SameError(e);
                await r.SameAccept("XGROUP", "CREATE", k, "g3", "0", "ENTRIESREAD", "5", "MKSTREAM");
                await r.SameAccept("XGROUP", "SETID", k, "g3", "$", "ENTRIESREAD", "2");
                await r.SameAccept("XINFO", "STREAM", k, "full", "count", "-1");
                foreach (ReplyProtocolEnum p in _Protocols)
                {
                    await r.SameReply(p, ParserKit.Map<EmptyRequest, OkResult>(ParserKit.Parse("XGROUP", "HELP"), new OkResult(), p), "XGROUP", "HELP");
                    await r.SameReply(p, ParserKit.Map<EmptyRequest, OkResult>(ParserKit.Parse("XINFO", "help"), new OkResult(), p), "XINFO", "help");
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-10", "XACK, XACKDEL, XNACK, XPENDING, XCLAIM, and XAUTOCLAIM argument errors match Redis", async r =>
            {
                string k = r.Key("s");
                await Setup(r, k);
                string[][] errors = new string[][]
                {
                    new[] { "XACK", k, "g", "abc" },
                    new[] { "XACK", k, "g", "1", "abc" },
                    new[] { "XACK", k, "g", "-" },
                    new[] { "XACKDEL", k, "g", "IDS", "2", "1" },
                    new[] { "XACKDEL", k, "g", "IDS", "0", "1" },
                    new[] { "XACKDEL", k, "g", "KEEPREF", "ACKED", "IDS", "1", "1" },
                    new[] { "XACKDEL", k, "g", "IDS", "1", "x" },
                    new[] { "XACKDEL", k, "g", "IDS", "1", "1", "FOO" },
                    new[] { "XNACK", k, "g", "FOO", "IDS", "1", "1" },
                    new[] { "XNACK", k, "g", "IDS", "1", "1", "SILENT" },
                    new[] { "XNACK", k, "g", "SILENT", "FOO", "1", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "0", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "x", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "-1", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "2147483648", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "2147483647", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "2", "1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "1", "x" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "1", "1", "2" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "1", "1", "RETRYCOUNT" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "1", "1", "RETRYCOUNT", "x" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "1", "1", "RETRYCOUNT", "-1" },
                    new[] { "XNACK", k, "g", "SILENT", "IDS", "1", "1", "foo" },
                    new[] { "XPENDING", k, "g", "-" },
                    new[] { "XPENDING", k, "g", "-", "+" },
                    new[] { "XPENDING", k, "g", "-", "+", "x" },
                    new[] { "XPENDING", k, "g", "-", "+", "9223372036854775808" },
                    new[] { "XPENDING", k, "g", "abc", "+", "10" },
                    new[] { "XPENDING", k, "g", "-", "(+", "10" },
                    new[] { "XPENDING", k, "g", "-", "(0-0", "10" },
                    new[] { "XPENDING", k, "g", "x", "(0-0", "abc" },
                    new[] { "XPENDING", k, "g", "IDLE", "x", "-", "+", "10" },
                    new[] { "XPENDING", k, "g", "IDLE", "10", "-", "+" },
                    new[] { "XPENDING", k, "g", "IDLE", "10", "-", "+", "x" },
                    new[] { "XPENDING", k, "g", "IDLE", "10", "-", "+", "10", "c", "x" },
                    new[] { "XCLAIM", k, "g", "c", "x", "1" },
                    new[] { "XCLAIM", k, "g", "c", "0", "abc" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "IDLE" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "IDLE", "x" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "TIME", "x" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "RETRYCOUNT", "x" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "LASTID", "x" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "LASTID", "5-*" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "foo" },
                    new[] { "XCLAIM", k, "g", "c", "0", "1", "2", "JUSTID", "3" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "x", "0" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "abc" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "(18446744073709551615-18446744073709551615" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "0", "COUNT" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "0", "COUNT", "x" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "0", "COUNT", "0" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "0", "COUNT", "-1" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "0", "COUNT", "922337203685477581" },
                    new[] { "XAUTOCLAIM", k, "g", "c", "0", "0", "FOO" }
                };
                foreach (string[] e in errors) await r.SameError(e);
                await r.SameAccept("XNACK", k, "g", "silent", "ids", "1", "1", "retrycount", "2", "force", "FORCE", "RETRYCOUNT", "1");
                await r.SameAccept("XPENDING", k, "g", "-", "+", "10", "c", "ignored");
                await r.SameAccept("XPENDING", k, "g", "idle", "-1", "-", "+", "-1");
                await r.SameAccept("XCLAIM", k, "g", "c", "-1", "1", "IDLE", "-1", "TIME", "-1", "RETRYCOUNT", "-1", "FORCE", "JUSTID");
                await r.SameAccept("XAUTOCLAIM", k, "g", "c", "-1", "(0", "justid", "count", "5");
                await r.SameAccept("XAUTOCLAIM", k, "g", "c", "0", "+");
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-11", "XADD through XNACK replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("s");
                string missing = r.Key("missing");
                foreach (ReplyProtocolEnum p in _Protocols)
                {
                    await r.Run("DEL", k, missing);
                    await r.SameReply(p, Map<StreamAddRequest, StreamAddResult>(p, new StreamAddResult { Id = new StreamId(1, 1) }, "XADD", k, "1-1", "a", "1"), "XADD", k, "1-1", "a", "1");
                    await r.SameReply(p, Map<StreamAddRequest, StreamAddResult>(p, new StreamAddResult(), "XADD", missing, "NOMKSTREAM", "*", "a", "1"), "XADD", missing, "NOMKSTREAM", "*", "a", "1");
                    await r.SameReply(p, Map<KeyRequest, CountResult>(p, new CountResult { Count = 1 }, "XLEN", k), "XLEN", k);
                    await r.Run("XADD", k, "2-1", "b", "2", "c", "3");
                    StreamEntriesResult both = new StreamEntriesResult { KeyExists = true };
                    both.Entries.Add(E("1-1", "a", "1"));
                    both.Entries.Add(E("2-1", "b", "2", "c", "3"));
                    await r.SameReply(p, Map<StreamRangeRequest, StreamEntriesResult>(p, both, "XRANGE", k, "-", "+"), "XRANGE", k, "-", "+");
                    StreamEntriesResult last = new StreamEntriesResult { KeyExists = true };
                    last.Entries.Add(E("2-1", "b", "2", "c", "3"));
                    await r.SameReply(p, Map<StreamRangeRequest, StreamEntriesResult>(p, last, "XREVRANGE", k, "+", "-", "COUNT", "1"), "XREVRANGE", k, "+", "-", "COUNT", "1");
                    await r.SameReply(p, Map<StreamRangeRequest, StreamEntriesResult>(p, new StreamEntriesResult { KeyExists = true }, "XRANGE", k, "-", "+", "COUNT", "0"), "XRANGE", k, "-", "+", "COUNT", "0");
                    await r.SameReply(p, Map<StreamRangeRequest, StreamEntriesResult>(p, new StreamEntriesResult(), "XRANGE", missing, "-", "+", "COUNT", "0"), "XRANGE", missing, "-", "+", "COUNT", "0");
                    await r.SameReply(p, Map<StreamRangeRequest, StreamEntriesResult>(p, new StreamEntriesResult { KeyExists = true }, "XRANGE", k, "3", "+"), "XRANGE", k, "3", "+");
                    StreamCodesResult codes = new StreamCodesResult();
                    codes.Codes.Add(1);
                    codes.Codes.Add(-1);
                    await r.SameReply(p, Map<StreamDeleteExRequest, StreamCodesResult>(p, codes, "XDELEX", k, "IDS", "2", "1-1", "9-9"), "XDELEX", k, "IDS", "2", "1-1", "9-9");
                    await r.SameReply(p, Map<StreamIdsRequest, CountResult>(p, new CountResult { Count = 0 }, "XDEL", k, "1-1"), "XDEL", k, "1-1");
                    await r.SameReply(p, Map<StreamSetIdRequest, OkResult>(p, new OkResult(), "XSETID", k, "5-5"), "XSETID", k, "5-5");
                    await r.SameReply(p, Map<StreamGroupCreateRequest, OkResult>(p, new OkResult(), "XGROUP", "CREATE", k, "g", "$"), "XGROUP", "CREATE", k, "g", "$");
                    await r.SameReply(p, Map<StreamGroupSetIdRequest, OkResult>(p, new OkResult(), "XGROUP", "SETID", k, "g", "0"), "XGROUP", "SETID", k, "g", "0");
                    await r.SameReply(p, Map<StreamConsumerRequest, CountResult>(p, new CountResult { Count = 1 }, "XGROUP", "CREATECONSUMER", k, "g", "c"), "XGROUP", "CREATECONSUMER", k, "g", "c");
                    await r.SameReply(p, Map<StreamConsumerRequest, CountResult>(p, new CountResult { Count = 0 }, "XGROUP", "DELCONSUMER", k, "g", "c"), "XGROUP", "DELCONSUMER", k, "g", "c");
                    await r.SameReply(p, Map<StreamAcknowledgeRequest, CountResult>(p, new CountResult { Count = 0 }, "XACK", k, "g", "2-1"), "XACK", k, "g", "2-1");
                    StreamCodesResult none = new StreamCodesResult();
                    none.Codes.Add(-1);
                    await r.SameReply(p, Map<StreamAcknowledgeDeleteRequest, StreamCodesResult>(p, none, "XACKDEL", k, "g", "IDS", "1", "1-1"), "XACKDEL", k, "g", "IDS", "1", "1-1");
                    await r.SameReply(p, Map<StreamNegativeAcknowledgeRequest, CountResult>(p, new CountResult { Count = 0 }, "XNACK", k, "g", "SILENT", "IDS", "1", "2-1"), "XNACK", k, "g", "SILENT", "IDS", "1", "2-1");
                    await r.SameReply(p, Map<StreamGroupRequest, CountResult>(p, new CountResult { Count = 1 }, "XGROUP", "DESTROY", k, "g"), "XGROUP", "DESTROY", k, "g");
                    await r.SameReply(p, Map<StreamTrimRequest, CountResult>(p, new CountResult { Count = 1 }, "XTRIM", k, "MAXLEN", "0"), "XTRIM", k, "MAXLEN", "0");
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-12", "XREAD and XREADGROUP replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("s");
                string k2 = r.Key("s2");
                foreach (ReplyProtocolEnum p in _Protocols)
                {
                    await r.Run("DEL", k, k2);
                    await r.Run("XADD", k, "1-1", "a", "1");
                    await r.Run("XADD", k, "2-1", "b", "2");
                    await r.SameReply(p, Map<StreamReadRequest, StreamReadResult>(p, Read(k, Item("1-1", "a", "1"), Item("2-1", "b", "2")), "XREAD", "STREAMS", k, k2, "0", "0"), "XREAD", "STREAMS", k, k2, "0", "0");
                    await r.SameReply(p, Map<StreamReadRequest, StreamReadResult>(p, Read(k, Item("1-1", "a", "1")), "XREAD", "COUNT", "1", "STREAMS", k, "0"), "XREAD", "COUNT", "1", "STREAMS", k, "0");
                    await r.SameReply(p, Map<StreamReadRequest, StreamReadResult>(p, new StreamReadResult(), "XREAD", "STREAMS", k, "$"), "XREAD", "STREAMS", k, "$");
                    await r.SameReply(p, Map<StreamReadRequest, StreamReadResult>(p, Read(k, Item("2-1", "b", "2")), "XREAD", "STREAMS", k, "+"), "XREAD", "STREAMS", k, "+");
                    StreamReadResult two = Read(k, Item("2-1", "b", "2"));
                    two.Streams.Add(new StreamReadStream { Key = k2 });
                    two.Streams[1].Items.Add(Item("3-1", "c", "3"));
                    await r.Run("XADD", k2, "3-1", "c", "3");
                    await r.SameReply(p, Map<StreamReadRequest, StreamReadResult>(p, two, "XREAD", "STREAMS", k, k2, "1-1", "0"), "XREAD", "STREAMS", k, k2, "1-1", "0");

                    await r.Run("XGROUP", "CREATE", k, "g", "0");
                    await r.SameReply(p, Map<StreamReadGroupRequest, StreamReadResult>(p, Read(k, Item("1-1", "a", "1")), "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", k, ">"), "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", k, ">");
                    await r.Run("XDEL", k, "1-1");
                    StreamReadItem deleted = new StreamReadItem { Id = StreamId.Parse("1-1"), Fields = null };
                    await r.SameReply(p, Map<StreamReadGroupRequest, StreamReadResult>(p, Read(k, deleted), "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, "0"), "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, "0");
                    await r.SameReply(p, Map<StreamReadGroupRequest, StreamReadResult>(p, Read(k), "XREADGROUP", "GROUP", "g", "other", "STREAMS", k, "0"), "XREADGROUP", "GROUP", "g", "other", "STREAMS", k, "0");
                    StreamReadItem claimed = Item("2-1", "b", "2");
                    claimed.HasClaimInfo = true;
                    await r.SameReply(p, Map<StreamReadGroupRequest, StreamReadResult>(p, Read(k, claimed), "XREADGROUP", "GROUP", "g", "c", "CLAIM", "100000000", "STREAMS", k, ">"), "XREADGROUP", "GROUP", "g", "c", "CLAIM", "100000000", "STREAMS", k, ">");
                    await r.SameReply(p, Map<StreamReadGroupRequest, StreamReadResult>(p, new StreamReadResult(), "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, ">"), "XREADGROUP", "GROUP", "g", "c", "STREAMS", k, ">");
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-13", "XPENDING, XCLAIM, and XAUTOCLAIM replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("s");
                foreach (ReplyProtocolEnum p in _Protocols)
                {
                    await r.Run("DEL", k);
                    await r.Run("XADD", k, "1-1", "a", "1");
                    await r.Run("XADD", k, "2-1", "b", "2");
                    await r.Run("XADD", k, "3-1", "c", "3");
                    await r.Run("XGROUP", "CREATE", k, "g", "0");
                    await r.Run("XGROUP", "CREATE", k, "empty", "$");
                    await r.Run("XREADGROUP", "GROUP", "g", "c1", "STREAMS", k, ">");

                    StreamPendingSummaryResult summary = new StreamPendingSummaryResult { Count = 3, MinId = StreamId.Parse("1-1"), MaxId = StreamId.Parse("3-1") };
                    summary.Consumers.Add(new StreamPendingConsumer { Consumer = B("c1"), Count = 3 });
                    await r.SameReply(p, Map<StreamGroupRequest, StreamPendingSummaryResult>(p, summary, "XPENDING", k, "g"), "XPENDING", k, "g");
                    await r.SameReply(p, Map<StreamGroupRequest, StreamPendingSummaryResult>(p, new StreamPendingSummaryResult(), "XPENDING", k, "empty"), "XPENDING", k, "empty");

                    StreamClaimResult claim = new StreamClaimResult();
                    claim.Entries.Add(E("1-1", "a", "1"));
                    await r.SameReply(p, Map<StreamClaimRequest, StreamClaimResult>(p, claim, "XCLAIM", k, "g", "c2", "0", "1-1", "TIME", "1000", "RETRYCOUNT", "5"), "XCLAIM", k, "g", "c2", "0", "1-1", "TIME", "1000", "RETRYCOUNT", "5");
                    StreamClaimResult justId = new StreamClaimResult();
                    justId.Ids.Add(StreamId.Parse("2-1"));
                    await r.SameReply(p, Map<StreamClaimRequest, StreamClaimResult>(p, justId, "XCLAIM", k, "g", "c2", "0", "2-1", "JUSTID"), "XCLAIM", k, "g", "c2", "0", "2-1", "JUSTID");
                    await r.SameReply(p, Map<StreamClaimRequest, StreamClaimResult>(p, new StreamClaimResult(), "XCLAIM", k, "g", "c2", "100000000", "3-1"), "XCLAIM", k, "g", "c2", "100000000", "3-1");

                    StreamPendingRangeResult range = new StreamPendingRangeResult();
                    range.Entries.Add(new StreamPendingItem { Id = StreamId.Parse("1-1"), Consumer = B("c2"), IdleMs = 0, DeliveryCount = 5 });
                    range.Entries.Add(new StreamPendingItem { Id = StreamId.Parse("2-1"), Consumer = B("c2"), IdleMs = 0, DeliveryCount = 1 });
                    range.Entries.Add(new StreamPendingItem { Id = StreamId.Parse("3-1"), Consumer = B("c1"), IdleMs = 0, DeliveryCount = 1 });
                    await SameMasked(r, p, Map<StreamPendingRangeRequest, StreamPendingRangeResult>(p, range, "XPENDING", k, "g", "-", "+", "10"), "XPENDING", k, "g", "-", "+", "10");
                    StreamPendingRangeResult one = new StreamPendingRangeResult();
                    one.Entries.Add(range.Entries[2]);
                    await SameMasked(r, p, Map<StreamPendingRangeRequest, StreamPendingRangeResult>(p, one, "XPENDING", k, "g", "IDLE", "0", "(2-1", "+", "5", "c1"), "XPENDING", k, "g", "IDLE", "0", "(2-1", "+", "5", "c1");
                    await r.SameReply(p, Map<StreamPendingRangeRequest, StreamPendingRangeResult>(p, new StreamPendingRangeResult(), "XPENDING", k, "g", "-", "+", "0"), "XPENDING", k, "g", "-", "+", "0");

                    await r.Run("XDEL", k, "3-1");
                    StreamAutoClaimResult auto = new StreamAutoClaimResult { NextStart = StreamId.Min };
                    auto.Entries.Add(E("1-1", "a", "1"));
                    auto.Entries.Add(E("2-1", "b", "2"));
                    auto.DeletedIds.Add(StreamId.Parse("3-1"));
                    await r.SameReply(p, Map<StreamAutoClaimRequest, StreamAutoClaimResult>(p, auto, "XAUTOCLAIM", k, "g", "c3", "0", "0", "COUNT", "10"), "XAUTOCLAIM", k, "g", "c3", "0", "0", "COUNT", "10");
                    StreamAutoClaimResult autoIds = new StreamAutoClaimResult { NextStart = StreamId.Parse("2-1") };
                    autoIds.Ids.Add(StreamId.Parse("1-1"));
                    await r.SameReply(p, Map<StreamAutoClaimRequest, StreamAutoClaimResult>(p, autoIds, "XAUTOCLAIM", k, "g", "c4", "0", "-", "COUNT", "1", "JUSTID"), "XAUTOCLAIM", k, "g", "c4", "0", "-", "COUNT", "1", "JUSTID");
                }
            }));

            cases.Add(ParserKit.Diff("T-PRS-XST-14", "XINFO STREAM, STREAM FULL, GROUPS, and CONSUMERS replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("s");
                string e = r.Key("e");
                foreach (ReplyProtocolEnum p in _Protocols)
                {
                    await r.Run("DEL", k, e);
                    await r.Run("XADD", k, "1-1", "a", "1");
                    await r.Run("XADD", k, "2-1", "b", "2");
                    await r.Run("XGROUP", "CREATE", k, "g", "0");
                    await r.Run("XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", k, ">");
                    await r.Run("XCLAIM", k, "g", "c", "0", "1-1", "TIME", "1000", "RETRYCOUNT", "2");
                    string raw = await r.Run(ReplyProtocolEnum.Resp2, "XINFO", "STREAM", k);

                    StreamInfoResult info = new StreamInfoResult
                    {
                        Length = 2,
                        RadixTreeKeys = Field(raw, "radix-tree-keys"),
                        RadixTreeNodes = Field(raw, "radix-tree-nodes"),
                        LastGeneratedId = StreamId.Parse("2-1"),
                        MaxDeletedEntryId = StreamId.Min,
                        EntriesAdded = 2,
                        RecordedFirstEntryId = StreamId.Parse("1-1"),
                        GroupCount = 1,
                        FirstEntry = E("1-1", "a", "1"),
                        LastEntry = E("2-1", "b", "2")
                    };
                    await r.SameReply(p, Map<StreamInfoRequest, StreamInfoResult>(p, info, "XINFO", "STREAM", k), "XINFO", "STREAM", k);

                    info.Entries.Add(E("1-1", "a", "1"));
                    info.Entries.Add(E("2-1", "b", "2"));
                    StreamGroupFullInfo g = new StreamGroupFullInfo { Name = B("g"), LastDeliveredId = StreamId.Parse("1-1"), EntriesRead = 1, Lag = 1, PelCount = 1 };
                    g.Pending.Add(new StreamPendingEntry { Id = StreamId.Parse("1-1"), Consumer = B("c"), DeliveredUnixMs = 1000, DeliveryCount = 2 });
                    StreamConsumerFullInfo c = new StreamConsumerFullInfo { Name = B("c"), PelCount = 1 };
                    c.Pending.Add(new StreamPendingEntry { Id = StreamId.Parse("1-1"), Consumer = B("c"), DeliveredUnixMs = 1000, DeliveryCount = 2 });
                    g.Consumers.Add(c);
                    info.Groups.Add(g);
                    await SameMasked(r, p, Map<StreamInfoRequest, StreamInfoResult>(p, info, "XINFO", "STREAM", k, "FULL"), "XINFO", "STREAM", k, "FULL");

                    StreamGroupInfoResult groups = new StreamGroupInfoResult();
                    groups.Groups.Add(new StreamGroupInfo { Name = B("g"), Consumers = 1, Pending = 1, LastDeliveredId = StreamId.Parse("1-1"), EntriesRead = 1, Lag = 1 });
                    await r.SameReply(p, Map<KeyRequest, StreamGroupInfoResult>(p, groups, "XINFO", "GROUPS", k), "XINFO", "GROUPS", k);

                    StreamConsumerInfoResult consumers = new StreamConsumerInfoResult();
                    consumers.Consumers.Add(new StreamConsumerInfo { Name = B("c"), Pending = 1 });
                    await SameMasked(r, p, Map<StreamGroupRequest, StreamConsumerInfoResult>(p, consumers, "XINFO", "CONSUMERS", k, "g"), "XINFO", "CONSUMERS", k, "g");

                    await r.Run("XADD", e, "1-1", "a", "1");
                    await r.Run("XADD", e, "2-1", "a", "1");
                    await r.Run("XDEL", e, "1-1", "2-1");
                    await r.Run("XGROUP", "CREATE", e, "g", "1-1");
                    string rawEmpty = await r.Run(ReplyProtocolEnum.Resp2, "XINFO", "STREAM", e);
                    StreamInfoResult empty = new StreamInfoResult
                    {
                        RadixTreeKeys = Field(rawEmpty, "radix-tree-keys"),
                        RadixTreeNodes = Field(rawEmpty, "radix-tree-nodes"),
                        LastGeneratedId = StreamId.Parse("2-1"),
                        MaxDeletedEntryId = StreamId.Parse("2-1"),
                        EntriesAdded = 2,
                        RecordedFirstEntryId = StreamId.Min,
                        GroupCount = 1
                    };
                    await r.SameReply(p, Map<StreamInfoRequest, StreamInfoResult>(p, empty, "XINFO", "STREAM", e), "XINFO", "STREAM", e);
                    string rawGroups = await r.Run(ReplyProtocolEnum.Resp2, "XINFO", "GROUPS", e);
                    StreamGroupInfoResult unknown = new StreamGroupInfoResult();
                    unknown.Groups.Add(new StreamGroupInfo
                    {
                        Name = B("g"),
                        LastDeliveredId = StreamId.Parse("1-1"),
                        EntriesRead = rawGroups.Contains("entries-read\r\n$-1", StringComparison.Ordinal) ? (long?)null : Field(rawGroups, "entries-read"),
                        Lag = rawGroups.Contains("lag\r\n$-1", StringComparison.Ordinal) ? (long?)null : Field(rawGroups, "lag")
                    });
                    await r.SameReply(p, Map<KeyRequest, StreamGroupInfoResult>(p, unknown, "XINFO", "GROUPS", e), "XINFO", "GROUPS", e);
                }
            }));
        }

        #region Helpers

        private static async Task Setup(RedisPair r, string key)
        {
            await r.Run("DEL", key);
            await r.Run("XADD", key, "1-1", "a", "1");
            await r.Run("XADD", key, "2-1", "b", "2");
            await r.Run("XGROUP", "CREATE", key, "g", "0");
        }

        private static CommandReply Map<TRequest, TResult>(ReplyProtocolEnum protocol, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            return ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, protocol);
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static StreamEntry E(string id, params string[] fields)
        {
            List<byte[]> list = new List<byte[]>();
            foreach (string f in fields) list.Add(B(f));
            return new StreamEntry(StreamId.Parse(id), list);
        }

        private static StreamReadItem Item(string id, params string[] fields)
        {
            List<byte[]> list = new List<byte[]>();
            foreach (string f in fields) list.Add(B(f));
            return new StreamReadItem { Id = StreamId.Parse(id), Fields = list };
        }

        private static StreamReadResult Read(string key, params StreamReadItem[] items)
        {
            StreamReadResult result = new StreamReadResult();
            StreamReadStream stream = new StreamReadStream { Key = key };
            stream.Items.AddRange(items);
            result.Streams.Add(stream);
            return result;
        }

        /// <summary>
        /// The integer after a named field in a raw RESP2 reply.
        /// </summary>
        private static long Field(string raw, string name)
        {
            Match m = Regex.Match(raw, "\\$" + name.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + Regex.Escape(name) + "\r\n:(-?\\d+)\r\n");
            Check.True(m.Success, "field " + name + " in " + CommandReplyWire.Escape(raw));
            return Int64.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Clock-dependent integers: the named idle and seen times, and the idle time of an <c>XPENDING</c> entry.
        /// </summary>
        private static string Mask(string wire)
        {
            string s = Regex.Replace(wire, "(\\$(?:4\r\nidle|8\r\ninactive|9\r\nseen-time|11\r\nactive-time)\r\n):-?\\d+\r\n", "$1:#\r\n");
            s = Regex.Replace(s, "(\\*4\r\n\\$\\d+\r\n\\d+-\\d+\r\n\\$\\d+\r\n[^\r]*\r\n):(-?\\d+)\r\n(:\\d+\r\n)", m => m.Groups[1].Value + ":#\r\n" + m.Groups[3].Value);
            return s;
        }

        private static async Task SameMasked(RedisPair r, ReplyProtocolEnum protocol, CommandReply mine, params string[] args)
        {
            string redis = await r.Run(protocol, args);
            string wire = CommandReplyWire.Render(mine, protocol);
            Check.Equal(CommandReplyWire.Escape(Mask(redis)), CommandReplyWire.Escape(Mask(wire)), protocol + " reply for '" + String.Join(" ", args) + "' (clock fields masked)");
        }

        #endregion

        #region Fake-Engine

        /// <summary>
        /// An engine whose <c>StreamReadAsync</c> returns a canned result; every other member throws.
        /// </summary>
        internal class ReadOnlyEngine : DispatchProxy
        {
            private StreamReadResult _Result = new StreamReadResult();

            internal static IDataTypeEngine Create(StreamReadResult result)
            {
                IDataTypeEngine engine = DispatchProxy.Create<IDataTypeEngine, ReadOnlyEngine>();
                ((ReadOnlyEngine)(object)engine)._Result = result;
                return engine;
            }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                if (targetMethod != null && targetMethod.Name == "StreamReadAsync") return Task.FromResult(_Result);
                throw new NotSupportedException(targetMethod?.Name);
            }
        }

        #endregion
    }
}
