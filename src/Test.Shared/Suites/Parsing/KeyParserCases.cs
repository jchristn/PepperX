namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-KEY: keys and expiry (<c>DEL</c>, <c>EXISTS</c>, <c>TYPE</c>, <c>KEYS</c>, <c>SCAN</c>, <c>RENAME</c>,
    /// <c>COPY</c>, <c>MOVE</c>, <c>OBJECT</c>, <c>MEMORY USAGE</c>, the expiry commands, and <c>SORT</c>).
    /// <c>FLUSHDB</c> is never sent to the reference Redis.
    /// </summary>
    internal static class KeyParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-KEY-01", "Key commands build their requests", () =>
            {
                Check.Equal(3, ParserKit.Request<KeysRequest>("del", "a", "b", "a").Keys.Count, "DEL keeps duplicates");
                Check.Equal(1, ParserKit.Request<KeysRequest>("UNLINK", "a").Keys.Count, "UNLINK");
                Check.Equal(2, ParserKit.Request<KeysRequest>("EXISTS", "a", "a").Keys.Count, "EXISTS");
                Check.Equal(2, ParserKit.Request<KeysRequest>("TOUCH", "a", "b").Keys.Count, "TOUCH");
                Check.Equal("a", ParserKit.Request<KeyRequest>("TYPE", "a").Key, "TYPE");
                Check.Equal("x*", Encoding.UTF8.GetString(ParserKit.Request<KeyPatternRequest>("KEYS", "x*").Pattern), "KEYS");

                KeyScanRequest scan = ParserKit.Request<KeyScanRequest>("SCAN", "18446744073709551615");
                Check.Equal(UInt64.MaxValue, scan.Cursor, "SCAN cursor");
                Check.Equal(10L, scan.Count, "SCAN default count");
                Check.True(scan.Pattern == null && scan.TypeName == null, "SCAN no filters");
                scan = ParserKit.Request<KeyScanRequest>("scan", "5", "match", "p*", "count", "100", "type", "STRING", "TYPE", "zset");
                Check.Equal("p*", Encoding.UTF8.GetString(scan.Pattern!), "MATCH");
                Check.Equal(100L, scan.Count, "COUNT");
                Check.Equal("zset", scan.TypeName, "the last TYPE wins, lower-cased");
                Check.True(ParserKit.Request<KeyScanRequest>("SCAN", "0", "MATCH", "*").Pattern == null, "MATCH * is no pattern");

                KeyRenameRequest rename = ParserKit.Request<KeyRenameRequest>("RENAMENX", "a", "b");
                Check.True(rename.OnlyIfDestinationMissing, "RENAMENX");
                Check.Equal(2, rename.GetKeys().Count, "RENAME keys");
                Check.False(ParserKit.Request<KeyRenameRequest>("RENAME", "a", "a").OnlyIfDestinationMissing, "RENAME onto itself parses");

                KeyCopyRequest copy = ParserKit.Request<KeyCopyRequest>("COPY", "a", "a", "db", "3", "replace");
                Check.Equal(3, copy.DestinationDatabase!.Value, "COPY DB");
                Check.True(copy.Replace, "COPY REPLACE");
                Check.False(ParserKit.Request<KeyCopyRequest>("COPY", "a", "b").DestinationDatabase.HasValue, "COPY without DB");
                Check.Equal(0, ParserKit.Request<KeyMoveRequest>("MOVE", "a", "0").DestinationDatabase, "MOVE");

                Check.Equal(FlushModeEnum.Default, ParserKit.Request<KeyFlushRequest>("FLUSHDB").Mode, "FLUSHDB");
                Check.Equal(FlushModeEnum.Async, ParserKit.Request<KeyFlushRequest>("flushdb", "async").Mode, "FLUSHDB ASYNC");
                Check.Equal(FlushModeEnum.Sync, ParserKit.Request<KeyFlushRequest>("FLUSHDB", "SYNC").Mode, "FLUSHDB SYNC");
                ParserKit.Error("ERR syntax error", "FLUSHDB", "FOO");
                ParserKit.Error("ERR syntax error", "FLUSHDB", "SYNC", "ASYNC");
                ParserKit.Request<EmptyRequest>("RANDOMKEY");
                ParserKit.Request<EmptyRequest>("DBSIZE");

                Check.Equal(ObjectInfoKindEnum.Encoding, ParserKit.Request<KeyObjectRequest>("OBJECT", "encoding", "a").Kind, "OBJECT ENCODING");
                Check.Equal(ObjectInfoKindEnum.Frequency, ParserKit.Request<KeyObjectRequest>("OBJECT", "FREQ", "a").Kind, "OBJECT FREQ");
                Check.Equal(ObjectInfoKindEnum.IdleTime, ParserKit.Request<KeyObjectRequest>("OBJECT", "IdleTime", "a").Kind, "OBJECT IDLETIME");
                KeyObjectRequest refCount = ParserKit.Request<KeyObjectRequest>("OBJECT", "REFCOUNT", "a");
                Check.Equal(ObjectInfoKindEnum.RefCount, refCount.Kind, "OBJECT REFCOUNT");
                Check.Equal("a", refCount.Key, "OBJECT key");
                Check.Equal("OBJECT|HELP", ParserKit.Parse("OBJECT", "HELP").Name, "OBJECT HELP");
                Check.Equal(5L, ParserKit.Request<KeyMemoryUsageRequest>("MEMORY", "USAGE", "a").Samples, "MEMORY USAGE default samples");
                Check.Equal(0L, ParserKit.Request<KeyMemoryUsageRequest>("memory", "usage", "a", "samples", "0").Samples, "SAMPLES 0 means all");

                KeyExpireRequest expire = ParserKit.Request<KeyExpireRequest>("EXPIRE", "a", "-5");
                Check.Equal(ExpirationKindEnum.Seconds, expire.Expiration.Kind, "EXPIRE seconds");
                Check.Equal(-5L, expire.Expiration.Value, "negative expiry parses (it deletes)");
                Check.Equal(ExpiryConditionEnum.Always, expire.Condition, "no condition");
                Check.Equal(ExpiryConditionEnum.IfNoExpiry, ParserKit.Request<KeyExpireRequest>("PEXPIRE", "a", "5", "nx", "NX").Condition, "NX");
                Check.Equal(ExpiryConditionEnum.IfHasExpiry, ParserKit.Request<KeyExpireRequest>("EXPIREAT", "a", "5", "XX").Condition, "XX");
                Check.Equal(ExpiryConditionEnum.IfGreater, ParserKit.Request<KeyExpireRequest>("EXPIRE", "a", "5", "GT").Condition, "GT");
                KeyExpireRequest xxlt = ParserKit.Request<KeyExpireRequest>("PEXPIREAT", "a", "5", "xx", "lt");
                Check.Equal(ExpirationKindEnum.UnixMilliseconds, xxlt.Expiration.Kind, "PEXPIREAT");
                Check.Equal(ExpiryConditionEnum.IfLess, xxlt.Condition, "XX LT compares");
                Check.True(xxlt.RequireExistingExpiry, "XX LT also requires an expiry");
                Check.False(ParserKit.Request<KeyExpireRequest>("EXPIRE", "a", "5", "LT").RequireExistingExpiry, "LT alone");
                Check.Equal("a", ParserKit.Request<KeyRequest>("PERSIST", "a").Key, "PERSIST");
                Check.Equal("a", ParserKit.Request<KeyRequest>("PEXPIRETIME", "a").Key, "PEXPIRETIME");

                KeySortRequest sort = ParserKit.Request<KeySortRequest>("SORT", "a");
                Check.Equal(-1L, sort.Count, "SORT all");
                Check.True(sort.Destination == null && sort.ByPattern == null, "SORT defaults");
                sort = ParserKit.Request<KeySortRequest>("sort", "a", "by", "w_*", "limit", "1", "2", "get", "#", "GET", "h_*->f", "desc", "alpha", "store", "d");
                Check.Equal("w_*", Encoding.UTF8.GetString(sort.ByPattern!), "BY");
                Check.Equal(1L, sort.Offset, "LIMIT offset");
                Check.Equal(2L, sort.Count, "LIMIT count");
                Check.Equal(2, sort.GetPatterns.Count, "GET patterns");
                Check.True(sort.Descending && sort.Alpha, "DESC ALPHA");
                Check.Equal("d", sort.Destination, "STORE");
                Check.Equal(2, sort.GetKeys().Count, "SORT STORE keys");
                Check.False(ParserKit.Request<KeySortRequest>("SORT", "a", "DESC", "ASC").Descending, "the last order wins");
            }));

            cases.Add(ParserKit.Fixed("T-PRS-KEY-02", "Container-wide and engine-free entries", () =>
            {
                foreach (string name in new string[] { "KEYS", "SCAN", "DBSIZE", "RANDOMKEY", "FLUSHDB" })
                {
                    DataTypeCommandSpec? spec;
                    Check.True(DataTypeCommandParser.TryGetSpec(name, out spec) && spec != null && spec.IsContainerWide, name + " is container-wide");
                }
                DataTypeCommandSpec? del;
                Check.True(DataTypeCommandParser.TryGetSpec("DEL", out del) && del != null && !del.IsContainerWide, "DEL is not container-wide");
                DataTypeCommand help = ParserKit.Parse("OBJECT", "HELP");
                Check.True((help.Spec.Flags & DataTypeCommandFlagsEnum.NoEngine) != 0, "OBJECT HELP needs no engine");
            }));

            cases.Add(ParserKit.Diff("T-PRS-KEY-03", "Key command errors match Redis", async r =>
            {
                string k = r.Key("e");
                string t = r.Key("t");
                string[][] errors = new string[][]
                {
                    new string[] { "SCAN", "abc" },
                    new string[] { "SCAN", "-1" },
                    new string[] { "SCAN", "18446744073709551616" },
                    new string[] { "SCAN", "0", "COUNT", "0" },
                    new string[] { "SCAN", "0", "COUNT", "-1" },
                    new string[] { "SCAN", "0", "COUNT", "abc" },
                    new string[] { "SCAN", "0", "COUNT" },
                    new string[] { "SCAN", "0", "MATCH" },
                    new string[] { "SCAN", "0", "TYPE" },
                    new string[] { "SCAN", "0", "NOVALUES" },
                    new string[] { "SCAN", "0", "NOSCORES" },
                    new string[] { "SCAN", "0", "FOO" },
                    new string[] { "SCAN", "0", "TYPE", "foo", "COUNT", "0" },
                    new string[] { "COPY", k, k },
                    new string[] { "COPY", k, t, "DB" },
                    new string[] { "COPY", k, t, "DB", "abc" },
                    new string[] { "COPY", k, t, "DB", "-1" },
                    new string[] { "COPY", k, t, "DB", "4294967296" },
                    new string[] { "COPY", k, t, "FOO" },
                    new string[] { "COPY", k, t, "FOO", "DB", "99" },
                    new string[] { "MOVE", k, "abc" },
                    new string[] { "MOVE", k, "-1" },
                    new string[] { "MOVE", k, "2147483648" },
                    new string[] { "OBJECT", "FOO" },
                    new string[] { "OBJECT", "FOO", k },
                    new string[] { "OBJECT", "ENCODING" },
                    new string[] { "OBJECT", "ENCODING", k, "x" },
                    new string[] { "OBJECT", "HELP", "x" },
                    new string[] { "MEMORY", "FOO" },
                    new string[] { "MEMORY", "USAGE" },
                    new string[] { "MEMORY", "USAGE", k, "SAMPLES" },
                    new string[] { "MEMORY", "USAGE", k, "SAMPLES", "-1" },
                    new string[] { "MEMORY", "USAGE", k, "SAMPLES", "abc" },
                    new string[] { "MEMORY", "USAGE", k, "FOO" },
                    new string[] { "EXPIRE", k, "100", "FOO" },
                    new string[] { "EXPIRE", k, "abc", "foo" },
                    new string[] { "EXPIRE", k, "abc", "NX" },
                    new string[] { "EXPIRE", k, "abc" },
                    new string[] { "EXPIRE", k, "abc", "NX", "XX" },
                    new string[] { "EXPIRE", k, "100", "NX", "XX" },
                    new string[] { "EXPIRE", k, "100", "XX", "NX" },
                    new string[] { "EXPIRE", k, "100", "NX", "GT" },
                    new string[] { "EXPIRE", k, "100", "LT", "NX" },
                    new string[] { "EXPIRE", k, "100", "GT", "LT" },
                    new string[] { "EXPIRE", k, "100", "GT", "LT", "NX" },
                    new string[] { "EXPIRE", k, "100", "NX", "XX", "FOO" },
                    new string[] { "EXPIRE", k, "9223372036854775" },
                    new string[] { "EXPIRE", k, "9223372036854776" },
                    new string[] { "EXPIRE", k, "-9223372036854776" },
                    new string[] { "PEXPIRE", k, "9223372036854775807" },
                    new string[] { "EXPIREAT", k, "9223372036854776" },
                    new string[] { "EXPIREAT", k, "-9223372036854776" },
                    new string[] { "PEXPIREAT", k, "1.5" },
                    new string[] { "SORT", k, "FOO" },
                    new string[] { "SORT", k, "LIMIT", "0" },
                    new string[] { "SORT", k, "LIMIT", "a", "1" },
                    new string[] { "SORT", k, "LIMIT", "0", "b" },
                    new string[] { "SORT", k, "LIMIT", "a", "b", "FOO" },
                    new string[] { "SORT", k, "FOO", "LIMIT", "a", "b" },
                    new string[] { "SORT", k, "BY" },
                    new string[] { "SORT", k, "GET" },
                    new string[] { "SORT", k, "STORE" },
                    new string[] { "SORT", k, "STORE", t, "LIMIT", "a", "0" },
                    new string[] { "SORT_RO", k, "STORE", t },
                    new string[] { "SORT_RO", k, "LIMIT", "0", "1", "FOO" }
                };
                foreach (string[] a in errors) await r.SameError(a);
                Check.Equal(":0\r\n", await r.Run("EXISTS", k, t), "no error case wrote a key");
            }));

            cases.Add(ParserKit.Diff("T-PRS-KEY-04", "Forms Redis accepts parse too", async r =>
            {
                string k = r.Key("a");
                string t = r.Key("t");
                await r.Run("SET", k, "v");
                string[][] accepted = new string[][]
                {
                    new string[] { "SCAN", "0", "TYPE", "foo", "MATCH", k },
                    new string[] { "SCAN", "0", "TYPE", "STRING", "COUNT", "1", "MATCH", k },
                    new string[] { "SCAN", "0", "TYPE", "string", "TYPE", "list", "MATCH", k, "COUNT", "1000" },
                    new string[] { "COPY", k, t, "REPLACE", "REPLACE" },
                    new string[] { "EXPIRE", k, "100", "NX", "NX" },
                    new string[] { "EXPIRE", k, "100", "XX", "GT" },
                    new string[] { "EXPIRE", k, "100", "xx", "lt" },
                    new string[] { "EXPIREAT", k, "9223372036854775" },
                    new string[] { "PEXPIREAT", k, "9223372036854775807" },
                    new string[] { "MEMORY", "USAGE", k, "SAMPLES", "0", "samples", "3" },
                    new string[] { "OBJECT", "help" },
                    new string[] { "RENAMENX", k, k },
                    new string[] { "RENAME", k, k },
                    new string[] { "SORT", t, "BY", "nosort", "LIMIT", "-5", "-1", "ALPHA", "DESC", "ASC", "GET", "#", "GET", "#" },
                    new string[] { "SORT_RO", t, "ALPHA" }
                };
                foreach (string[] a in accepted) await r.SameAccept(a);
                await r.SameAccept("PEXPIRE", k, "-9223372036854775808");
            }));

            cases.Add(ParserKit.Diff("T-PRS-KEY-05", "Key command replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("k");
                string t = r.Key("t");
                string l = r.Key("l");
                string missing = r.Key("missing");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", k, t, l);
                    await r.Run("SET", k, "abc");
                    await r.SameReply(p, ParserKit.Map<KeysRequest, CountResult>(ParserKit.Parse("EXISTS", k, k, t), new CountResult { Count = 2 }, p), "EXISTS", k, k, t);
                    await r.SameReply(p, ParserKit.Map<KeysRequest, CountResult>(ParserKit.Parse("TOUCH", k, t), new CountResult { Count = 1 }, p), "TOUCH", k, t);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyTypeResult>(ParserKit.Parse("TYPE", k), new KeyTypeResult { Exists = true, TypeName = "string" }, p), "TYPE", k);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyTypeResult>(ParserKit.Parse("TYPE", t), new KeyTypeResult(), p), "TYPE", t);
                    await r.SameReply(p, ParserKit.Map<KeyPatternRequest, KeyListResult>(ParserKit.Parse("KEYS", k), new KeyListResult { Keys = new List<string> { k } }, p), "KEYS", k);
                    await r.SameReply(p, ParserKit.Map<KeyScanRequest, KeyScanResult>(ParserKit.Parse("SCAN", "0", "MATCH", k, "COUNT", "100000000"), new KeyScanResult { NextCursor = 0, Keys = new List<string> { k } }, p), "SCAN", "0", "MATCH", k, "COUNT", "100000000");
                    await r.SameReply(p, ParserKit.Map<KeyCopyRequest, BooleanResult>(ParserKit.Parse("COPY", k, t), new BooleanResult { Value = true }, p), "COPY", k, t);
                    await r.SameReply(p, ParserKit.Map<KeyCopyRequest, BooleanResult>(ParserKit.Parse("COPY", k, t), new BooleanResult(), p), "COPY", k, t);
                    await r.SameReply(p, ParserKit.Map<KeyRenameRequest, BooleanResult>(ParserKit.Parse("RENAMENX", k, t), new BooleanResult(), p), "RENAMENX", k, t);
                    await r.SameReply(p, ParserKit.Map<KeyRenameRequest, BooleanResult>(ParserKit.Parse("RENAME", t, l), new BooleanResult { Value = true }, p), "RENAME", t, l);
                    await r.SameReply(p, ParserKit.Map<KeysRequest, CountResult>(ParserKit.Parse("DEL", l, t), new CountResult { Count = 1 }, p), "DEL", l, t);
                    await r.SameReply(p, ParserKit.Map<KeyMoveRequest, BooleanResult>(ParserKit.Parse("MOVE", missing, "14"), new BooleanResult(), p), "MOVE", missing, "14");

                    await r.SameReply(p, ParserKit.Map<KeyObjectRequest, KeyObjectResult>(ParserKit.Parse("OBJECT", "ENCODING", k), new KeyObjectResult { Exists = true, Encoding = "embstr" }, p), "OBJECT", "ENCODING", k);
                    await r.SameReply(p, ParserKit.Map<KeyObjectRequest, KeyObjectResult>(ParserKit.Parse("OBJECT", "ENCODING", missing), new KeyObjectResult(), p), "OBJECT", "ENCODING", missing);
                    await r.SameReply(p, ParserKit.Map<KeyObjectRequest, KeyObjectResult>(ParserKit.Parse("OBJECT", "REFCOUNT", k), new KeyObjectResult { Exists = true, Value = 1 }, p), "OBJECT", "REFCOUNT", k);
                    await r.SameReply(p, ParserKit.Map<KeyObjectRequest, KeyObjectResult>(ParserKit.Parse("OBJECT", "IDLETIME", missing), new KeyObjectResult(), p), "OBJECT", "IDLETIME", missing);
                    await r.SameReply(p, ParserKit.Map<KeyObjectRequest, KeyObjectResult>(ParserKit.Parse("OBJECT", "FREQ", missing), new KeyObjectResult(), p), "OBJECT", "FREQ", missing);
                    await r.SameReply(p, ParserKit.Map<EmptyRequest, OkResult>(ParserKit.Parse("OBJECT", "HELP"), new OkResult(), p), "OBJECT", "HELP");
                    await r.SameReply(p, ParserKit.Map<KeyMemoryUsageRequest, KeyMemoryUsageResult>(ParserKit.Parse("MEMORY", "USAGE", missing), new KeyMemoryUsageResult(), p), "MEMORY", "USAGE", missing);

                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyExpiryResult>(ParserKit.Parse("TTL", missing), new KeyExpiryResult(), p), "TTL", missing);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyExpiryResult>(ParserKit.Parse("PTTL", k), new KeyExpiryResult { Exists = true, NowUnixMs = now }, p), "PTTL", k);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyExpiryResult>(ParserKit.Parse("EXPIRETIME", k), new KeyExpiryResult { Exists = true, NowUnixMs = now }, p), "EXPIRETIME", k);
                    await r.SameReply(p, ParserKit.Map<KeyExpireRequest, BooleanResult>(ParserKit.Parse("PEXPIREAT", k, "4102444800623", "NX"), new BooleanResult { Value = true }, p), "PEXPIREAT", k, "4102444800623", "NX");
                    await r.SameReply(p, ParserKit.Map<KeyExpireRequest, BooleanResult>(ParserKit.Parse("EXPIRE", k, "100", "NX"), new BooleanResult(), p), "EXPIRE", k, "100", "NX");
                    KeyExpiryResult far = new KeyExpiryResult { Exists = true, ExpiresUnixMs = 4102444800623, NowUnixMs = now };
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyExpiryResult>(ParserKit.Parse("EXPIRETIME", k), far, p), "EXPIRETIME", k);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyExpiryResult>(ParserKit.Parse("PEXPIRETIME", k), far, p), "PEXPIRETIME", k);
                    await r.Run("PEXPIRE", k, "100000");
                    now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    KeyExpiryResult soon = new KeyExpiryResult { Exists = true, ExpiresUnixMs = now + 100000, NowUnixMs = now };
                    await r.SameReply(p, ParserKit.Map<KeyRequest, KeyExpiryResult>(ParserKit.Parse("TTL", k), soon, p), "TTL", k);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, BooleanResult>(ParserKit.Parse("PERSIST", k), new BooleanResult { Value = true }, p), "PERSIST", k);
                    await r.SameReply(p, ParserKit.Map<KeyRequest, BooleanResult>(ParserKit.Parse("PERSIST", k), new BooleanResult(), p), "PERSIST", k);

                    await r.Run("RPUSH", l, "3", "1", "2");
                    List<byte[]?> sorted = new List<byte[]?> { Encoding.UTF8.GetBytes("1"), null, Encoding.UTF8.GetBytes("2"), null };
                    await r.SameReply(p, ParserKit.Map<KeySortRequest, KeySortResult>(ParserKit.Parse("SORT_RO", l, "LIMIT", "0", "2", "GET", "#", "GET", missing + "_*"), new KeySortResult { Values = sorted }, p), "SORT_RO", l, "LIMIT", "0", "2", "GET", "#", "GET", missing + "_*");
                    await r.SameReply(p, ParserKit.Map<KeySortRequest, KeySortResult>(ParserKit.Parse("SORT", l, "DESC", "STORE", t), new KeySortResult { StoredCount = 3 }, p), "SORT", l, "DESC", "STORE", t);
                    await r.SameReply(p, ParserKit.Map<KeySortRequest, KeySortResult>(ParserKit.Parse("SORT", missing), new KeySortResult(), p), "SORT", missing);
                }
                CommandReply none = ParserKit.Map<EmptyRequest, KeyRandomResult>(ParserKit.Parse("RANDOMKEY"), new KeyRandomResult(), ReplyProtocolEnum.Resp2);
                Check.Equal("$-1\r\n", ParserKit.Wire(none, ReplyProtocolEnum.Resp2), "RANDOMKEY empty in RESP2");
                Check.Equal("_\r\n", ParserKit.Wire(none, ReplyProtocolEnum.Resp3), "RANDOMKEY empty in RESP3");
                CommandReply one = ParserKit.Map<EmptyRequest, KeyRandomResult>(ParserKit.Parse("RANDOMKEY"), new KeyRandomResult { Key = "ab" }, ReplyProtocolEnum.Resp2);
                Check.Equal("$2\r\nab\r\n", ParserKit.Wire(one, ReplyProtocolEnum.Resp2), "RANDOMKEY key");
                CommandReply size = ParserKit.Map<EmptyRequest, CountResult>(ParserKit.Parse("DBSIZE"), new CountResult { Count = 7 }, ReplyProtocolEnum.Resp3);
                Check.Equal(":7\r\n", ParserKit.Wire(size, ReplyProtocolEnum.Resp3), "DBSIZE");
                CommandReply flushed = ParserKit.Map<KeyFlushRequest, OkResult>(ParserKit.Parse("FLUSHDB"), new OkResult(), ReplyProtocolEnum.Resp2);
                Check.Equal("+OK\r\n", ParserKit.Wire(flushed, ReplyProtocolEnum.Resp2), "FLUSHDB");
            }));
        }
    }
}
