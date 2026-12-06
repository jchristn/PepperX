namespace Test.Shared.Suites.Parsing
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS-HSH: the hash commands, including the field-expiry commands (<c>HEXPIRE</c>, <c>HTTL</c>,
    /// <c>HGETEX</c>, <c>HSETEX</c>, and the rest).
    /// </summary>
    internal static class HashParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(ParserKit.Fixed("T-PRS-HSH-01", "Hash commands build their requests", () =>
            {
                HashSetRequest set = ParserKit.Request<HashSetRequest>("hset", "k", "f1", "v1", "f2", "v2");
                Check.Equal("k", set.Key, "key");
                Check.Equal(2, set.Fields.Count, "pairs");
                Check.Equal("f2", Text(set.Fields[1].Field), "second field");
                Check.Equal("v2", Text(set.Fields[1].Value), "second value");
                Check.False(set.OnlyIfNew, "HSET sets unconditionally");
                Check.True(ParserKit.Request<HashSetRequest>("HSETNX", "k", "f", "v").OnlyIfNew, "HSETNX only if new");
                Check.Equal(1, ParserKit.Request<HashFieldsRequest>("HGET", "k", "f").Fields.Count, "HGET one field");
                Check.Equal(3, ParserKit.Request<HashFieldsRequest>("HMGET", "k", "a", "b", "a").Fields.Count, "HMGET keeps duplicates");
                HashGetAllRequest keys = ParserKit.Request<HashGetAllRequest>("HKEYS", "k");
                Check.True(keys.IncludeFields && !keys.IncludeValues, "HKEYS fields only");
                HashGetAllRequest vals = ParserKit.Request<HashGetAllRequest>("HVALS", "k");
                Check.True(!vals.IncludeFields && vals.IncludeValues, "HVALS values only");
                Check.Equal(-5L, ParserKit.Request<HashIncrementRequest>("HINCRBY", "k", "f", "-5").Delta, "HINCRBY delta");
                Check.Equal(1.5, ParserKit.Request<HashIncrementFloatRequest>("HINCRBYFLOAT", "k", "f", "1.5").Delta, "HINCRBYFLOAT delta");

                HashRandomFieldRequest rand = ParserKit.Request<HashRandomFieldRequest>("HRANDFIELD", "k");
                Check.False(rand.Count.HasValue, "no count");
                rand = ParserKit.Request<HashRandomFieldRequest>("HRANDFIELD", "k", "-3", "withvalues");
                Check.Equal(-3L, rand.Count!.Value, "negative count");
                Check.True(rand.WithValues, "WITHVALUES");

                MemberScanRequest scan = ParserKit.Request<MemberScanRequest>("HSCAN", "k", "18446744073709551615", "MATCH", "a*", "COUNT", "5", "MATCH", "*", "NOVALUES");
                Check.Equal(UInt64.MaxValue, scan.Cursor, "cursor");
                Check.True(scan.Pattern == null, "MATCH * means no pattern, last MATCH wins");
                Check.Equal(5L, scan.Count, "COUNT");
                Check.True(scan.NoValues, "NOVALUES");
                Check.Equal(10L, ParserKit.Request<MemberScanRequest>("HSCAN", "k", "0").Count, "default COUNT");
                Check.Equal("a*", Text(ParserKit.Request<MemberScanRequest>("HSCAN", "k", "0", "MATCH", "a*").Pattern!), "pattern");

                HashFieldExpireRequest exp = ParserKit.Request<HashFieldExpireRequest>("HPEXPIRE", "k", "1500", "FIELDS", "2", "a", "b", "gt", "GT");
                Check.Equal(ExpirationKindEnum.Milliseconds, exp.Expiration.Kind, "HPEXPIRE kind");
                Check.Equal(1500L, exp.Expiration.Value, "HPEXPIRE value");
                Check.Equal(ExpiryConditionEnum.IfGreater, exp.Condition, "condition after FIELDS, repeated");
                Check.Equal(2, exp.Fields.Count, "fields");
                Check.Equal(ExpirationKindEnum.UnixSeconds, ParserKit.Request<HashFieldExpireRequest>("HEXPIREAT", "k", "0", "FIELDS", "1", "a").Expiration.Kind, "HEXPIREAT kind");
                Check.Equal(ExpiryConditionEnum.IfNoExpiry, ParserKit.Request<HashFieldExpireRequest>("HEXPIRE", "k", "1", "NX", "FIELDS", "1", "a").Condition, "NX");
                Check.Equal(ExpiryConditionEnum.Always, ParserKit.Request<HashFieldExpireRequest>("HEXPIRE", "k", "1", "FIELDS", "1", "NX").Condition, "NX as a field name");

                HashFieldsRequest ttl = ParserKit.Request<HashFieldsRequest>("HTTL", "k", "fields", "2", "a", "b");
                Check.Equal(2, ttl.Fields.Count, "HTTL fields");

                HashGetExRequest getEx = ParserKit.Request<HashGetExRequest>("HGETEX", "k", "FIELDS", "1", "a", "PXAT", "100");
                Check.Equal(ExpirationKindEnum.UnixMilliseconds, getEx.Expiration.Kind, "HGETEX PXAT");
                Check.Equal(100L, getEx.Expiration.Value, "HGETEX value");
                Check.Equal(ExpirationKindEnum.Persist, ParserKit.Request<HashGetExRequest>("HGETEX", "k", "PERSIST", "FIELDS", "1", "a").Expiration.Kind, "PERSIST");
                Check.Equal(ExpirationKindEnum.None, ParserKit.Request<HashGetExRequest>("HGETEX", "k", "FIELDS", "1", "a").Expiration.Kind, "no expiration");

                HashSetExRequest setEx = ParserKit.Request<HashSetExRequest>("HSETEX", "k", "FXX", "KEEPTTL", "FIELDS", "2", "a", "1", "b", "2");
                Check.Equal(HashFieldSetConditionEnum.IfAllExist, setEx.Condition, "FXX");
                Check.Equal(ExpirationKindEnum.KeepTtl, setEx.Expiration.Kind, "KEEPTTL");
                Check.Equal(2, setEx.Fields.Count, "HSETEX pairs");
                Check.Equal("2", Text(setEx.Fields[1].Value), "HSETEX value");
                Check.Equal(HashFieldSetConditionEnum.IfNoneExist, ParserKit.Request<HashSetExRequest>("HSETEX", "k", "EX", "5", "FNX", "FIELDS", "1", "a", "1").Condition, "FNX");
            }));

            cases.Add(ParserKit.Diff("T-PRS-HSH-02", "Argument errors match Redis", async r =>
            {
                string k = r.Key("missing");
                string[][] all = new string[][]
                {
                    new string[] { "HSET", k, "a", "1", "b" },
                    new string[] { "HMSET", k, "a", "1", "b" },
                    new string[] { "HINCRBY", k, "a", "x" },
                    new string[] { "HINCRBY", k, "a", "9223372036854775808" },
                    new string[] { "HINCRBYFLOAT", k, "a", "x" },
                    new string[] { "HINCRBYFLOAT", k, "a", "inf" },
                    new string[] { "HINCRBYFLOAT", k, "a", "-inf" },
                    new string[] { "HINCRBYFLOAT", k, "a", "nan" },
                    new string[] { "HRANDFIELD", k, "x" },
                    new string[] { "HRANDFIELD", k, "1", "x" },
                    new string[] { "HRANDFIELD", k, "x", "WITHVALUES" },
                    new string[] { "HRANDFIELD", k, "1", "WITHVALUES", "x" },
                    new string[] { "HRANDFIELD", k, "-9223372036854775808" },
                    new string[] { "HRANDFIELD", k, "-4611686018427387904", "WITHVALUES" },
                    new string[] { "HRANDFIELD", k, "4611686018427387904", "WITHVALUES" },
                    new string[] { "HSCAN", k, "x" },
                    new string[] { "HSCAN", k, "-1" },
                    new string[] { "HSCAN", k, "18446744073709551616" },
                    new string[] { "HGETDEL", k, "FIELDS", "2", "a" },
                    new string[] { "HGETDEL", k, "FIELDS", "1", "a", "b" },
                    new string[] { "HGETDEL", k, "FOO", "1", "a" },
                    new string[] { "HGETDEL", k, "FIELDS", "x", "a" },
                    new string[] { "HGETDEL", k, "FIELDS", "0", "a" },
                    new string[] { "HTTL", k, "FIELDS", "2", "a" },
                    new string[] { "HPTTL", k, "FIELDS", "-1", "a" },
                    new string[] { "HEXPIRETIME", k, "FOO", "1", "a" },
                    new string[] { "HPEXPIRETIME", k, "FIELDS", "2147483648", "a" },
                    new string[] { "HPERSIST", k, "FIELDS", "0", "a" },
                    new string[] { "HPERSIST", k, "fieldz", "1", "a" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "2", "a" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "1", "a", "b" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "x", "a" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "0", "a" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "-1", "a" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "2147483648", "a", "b" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "3", "a", "b" },
                    new string[] { "HEXPIRE", k, "10", "NX", "XX", "FIELDS", "1", "a" },
                    new string[] { "HEXPIRE", k, "10", "nx", "gt", "FIELDS", "1", "a" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "1", "a", "NX", "XX" },
                    new string[] { "HEXPIRE", k, "10", "Foo", "1", "a" },
                    new string[] { "HEXPIRE", k, "10", "NX", "NX", "NX" },
                    new string[] { "HEXPIRE", k, "10", "NX", "NX", "FIELDS" },
                    new string[] { "HEXPIRE", k, "10", "NX", "FIELDS", "1" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "1", "a", "FIELDS", "1", "b" },
                    new string[] { "HEXPIRE", k, "10", "FIELDS", "1", "a", "FIELDS" },
                    new string[] { "HEXPIRE", k, "x", "FIELDS", "1", "a" },
                    new string[] { "HEXPIRE", k, "-1", "FOO", "1", "a" },
                    new string[] { "HEXPIRE", k, "9223372036854775807", "FOO", "1", "a" },
                    new string[] { "HEXPIRE", k, "70368744178", "FIELDS", "1", "a" },
                    new string[] { "HPEXPIRE", k, "9223372036854775807", "FIELDS", "1", "a" },
                    new string[] { "HEXPIREAT", k, "70368744178", "FIELDS", "1", "a" },
                    new string[] { "HPEXPIREAT", k, "70368744177664", "FIELDS", "1", "a" },
                    new string[] { "HPEXPIREAT", k, "-1", "FIELDS", "1", "a" },
                    new string[] { "HGETEX", k, "EX", "10", "PX", "10", "FIELDS", "1", "a" },
                    new string[] { "HGETEX", k, "PERSIST", "PERSIST", "PERSIST" },
                    new string[] { "HGETEX", k, "EX", "1", "EX", "x", "FIELDS", "1", "a" },
                    new string[] { "HGETEX", k, "EX", "x", "FIELDS", "1", "a" },
                    new string[] { "HGETEX", k, "EX", "-1", "FIELDS", "1", "a" },
                    new string[] { "HGETEX", k, "KEEPTTL", "FIELDS", "1", "a" },
                    new string[] { "HGETEX", k, "FIELDS", "0", "a" },
                    new string[] { "HGETEX", k, "FIELDS", "x", "a" },
                    new string[] { "HGETEX", k, "FIELDS", "2147483648", "a", "b" },
                    new string[] { "HGETEX", k, "FIELDS", "2", "a" },
                    new string[] { "HGETEX", k, "FIELDS", "1", "a", "b" },
                    new string[] { "HGETEX", k, "FIELDS", "1", "a", "EX" },
                    new string[] { "HGETEX", k, "FIELDS", "1", "a", "EX", "x" },
                    new string[] { "HGETEX", k, "EX", "1", "FIELDS" },
                    new string[] { "HGETEX", k, "PERSIST", "FIELDS", "1" },
                    new string[] { "HGETEX", k, "FIELDS", "1", "a", "FIELDS", "1", "b" },
                    new string[] { "HGETEX", k, "EX", "9223372036854775807", "FOO", "1", "a" },
                    new string[] { "HGETEX", k, "EXAT", "70368744178", "FIELDS", "1", "a" },
                    new string[] { "HSETEX", k, "FIELDS", "1", "a", "1", "b" },
                    new string[] { "HSETEX", k, "FIELDS", "2", "a", "1" },
                    new string[] { "HSETEX", k, "FIELDS", "0", "a", "1" },
                    new string[] { "HSETEX", k, "FIELDS", "2147483648", "a", "1" },
                    new string[] { "HSETEX", k, "FIELDS", "2147483647", "a", "1" },
                    new string[] { "HSETEX", k, "FNX", "FXX", "FIELDS", "1", "a", "1" },
                    new string[] { "HSETEX", k, "FNX", "FNX", "FIELDS", "1", "a", "1" },
                    new string[] { "HSETEX", k, "KEEPTTL", "EX", "1", "FIELDS", "1", "a", "1" },
                    new string[] { "HSETEX", k, "KEEPTTL", "KEEPTTL", "FIELDS", "1", "a", "1" },
                    new string[] { "HSETEX", k, "EX", "-1", "FIELDS", "1", "a", "1" },
                    new string[] { "HSETEX", k, "PERSIST", "FIELDS", "1", "a", "1" },
                    new string[] { "HSETEX", k, "FIELDS", "1", "a", "1", "EX" },
                    new string[] { "HSETEX", k, "FIELDS", "1", "a", "1", "EX", "x" },
                    new string[] { "HSETEX", k, "FIELDS", "1", "a", "1", "FIELDS", "1", "b", "2" },
                    new string[] { "HSETEX", k, "KEEPTTL", "FNX", "FIELDS" },
                    new string[] { "HSETEX", k, "FNX", "FIELDS", "1", "a" },
                    new string[] { "HSETEX", k, "PXAT", "70368744177664", "FIELDS", "1", "a", "1" }
                };
                foreach (string[] a in all) await r.SameError(a);

                string h = r.Key("h");
                await r.Run("HSET", h, "a", "1");
                string[][] existing = new string[][]
                {
                    new string[] { "HSCAN", h, "0", "COUNT", "0" },
                    new string[] { "HSCAN", h, "0", "COUNT", "-1" },
                    new string[] { "HSCAN", h, "0", "COUNT", "x" },
                    new string[] { "HSCAN", h, "0", "COUNT" },
                    new string[] { "HSCAN", h, "0", "MATCH" },
                    new string[] { "HSCAN", h, "0", "FOO" },
                    new string[] { "HSCAN", h, "0", "TYPE", "hash" }
                };
                foreach (string[] a in existing) await r.SameError(a);
            }));

            cases.Add(ParserKit.Diff("T-PRS-HSH-03", "Option forms Redis accepts parse", async r =>
            {
                string k = r.Key("h");
                await r.Run("HSET", k, "a", "1");
                string[][] all = new string[][]
                {
                    new string[] { "HSCAN", k, "0", "NOVALUES", "NOVALUES" },
                    new string[] { "HSCAN", k, "0", "count", "1", "match", "*", "novalues" },
                    new string[] { "HSCAN", k, "0", "MATCH", "a", "MATCH", "b" },
                    new string[] { "HSCAN", k, "0", "COUNT", "1000000" },
                    new string[] { "HRANDFIELD", r.Key("none"), "-4611686018427387903", "WITHVALUES" },
                    new string[] { "HRANDFIELD", r.Key("none"), "-9223372036854775807" },
                    new string[] { "HRANDFIELD", k, "0", "withvalues" },
                    new string[] { "HEXPIRE", k, "100", "NX", "NX", "FIELDS", "1", "a" },
                    new string[] { "HEXPIRE", k, "100", "FIELDS", "2", "a", "FOO" },
                    new string[] { "HEXPIRE", k, "100", "fields", "1", "nx", "XX" },
                    new string[] { "HPEXPIREAT", k, "70368744177663", "FIELDS", "1", "zz" },
                    new string[] { "HEXPIREAT", k, "70368744177", "FIELDS", "1", "zz" },
                    new string[] { "HGETEX", k, "FIELDS", "1", "a", "PERSIST" },
                    new string[] { "HGETEX", k, "ex", "100", "fields", "1", "a" },
                    new string[] { "HGETEX", k, "PXAT", "70368744177663", "FIELDS", "1", "zz" },
                    new string[] { "HSETEX", k, "FIELDS", "1", "b", "1", "KEEPTTL" },
                    new string[] { "HSETEX", k, "FIELDS", "1", "b", "1", "PX", "100000" },
                    new string[] { "HTTL", k, "fields", "1", "a" },
                    new string[] { "HINCRBYFLOAT", k, "n", "1e3" }
                };
                foreach (string[] a in all) await r.SameAccept(a);
            }));

            cases.Add(ParserKit.Diff("T-PRS-HSH-04", "Replies match Redis in RESP2 and RESP3", async r =>
            {
                string k = r.Key("h");
                string one = r.Key("one");
                string none = r.Key("none");
                foreach (ReplyProtocolEnum p in new[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    await r.Run("DEL", k, one);
                    await Same<HashSetRequest, CountResult>(r, p, new CountResult { Count = 2 }, "HSET", k, "f1", "v1", "f2", "v2");
                    await Same<HashSetRequest, CountResult>(r, p, new CountResult { Count = 0 }, "HSETNX", k, "f1", "x");
                    await Same<HashSetRequest, CountResult>(r, p, new CountResult { Count = 1 }, "HMSET", k, "f3", "v3");
                    await Same<HashFieldsRequest, HashValuesResult>(r, p, new HashValuesResult { Values = new List<byte[]?> { B("v1") } }, "HGET", k, "f1");
                    await Same<HashFieldsRequest, HashValuesResult>(r, p, new HashValuesResult { Values = new List<byte[]?> { null } }, "HGET", k, "nope");
                    await Same<HashFieldsRequest, HashValuesResult>(r, p, new HashValuesResult { Values = new List<byte[]?> { B("v1"), null } }, "HMGET", k, "f1", "nope");
                    HashEntriesResult all = new HashEntriesResult { Entries = new List<HashFieldEntry> { E("f1", "v1"), E("f2", "v2"), E("f3", "v3") } };
                    await Same<HashGetAllRequest, HashEntriesResult>(r, p, all, "HGETALL", k);
                    await Same<HashGetAllRequest, HashEntriesResult>(r, p, all, "HKEYS", k);
                    await Same<HashGetAllRequest, HashEntriesResult>(r, p, all, "HVALS", k);
                    await Same<HashGetAllRequest, HashEntriesResult>(r, p, new HashEntriesResult(), "HGETALL", none);
                    await Same<HashFieldsRequest, CountResult>(r, p, new CountResult { Count = 0 }, "HDEL", k, "nope");
                    await Same<HashFieldRequest, BooleanResult>(r, p, new BooleanResult { Value = true }, "HEXISTS", k, "f1");
                    await Same<KeyRequest, CountResult>(r, p, new CountResult { Count = 3 }, "HLEN", k);
                    await Same<HashFieldRequest, CountResult>(r, p, new CountResult { Count = 2 }, "HSTRLEN", k, "f1");
                    await Same<HashIncrementRequest, HashIncrementResult>(r, p, new HashIncrementResult { Value = 5 }, "HINCRBY", k, "n", "5");
                    await Same<HashIncrementFloatRequest, HashIncrementFloatResult>(r, p, new HashIncrementFloatResult { Value = 1.5, Text = B("1.5") }, "HINCRBYFLOAT", k, "fl", "1.5");
                    await r.Run("HDEL", k, "n", "fl");

                    await r.Run("HSET", one, "f", "v");
                    HashEntriesResult single = new HashEntriesResult { Entries = new List<HashFieldEntry> { E("f", "v") } };
                    HashEntriesResult twice = new HashEntriesResult { Entries = new List<HashFieldEntry> { E("f", "v"), E("f", "v") } };
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, single, "HRANDFIELD", one);
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, new HashEntriesResult(), "HRANDFIELD", none);
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, new HashEntriesResult(), "HRANDFIELD", none, "3");
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, single, "HRANDFIELD", one, "3");
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, single, "HRANDFIELD", one, "1", "WITHVALUES");
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, twice, "HRANDFIELD", one, "-2", "WITHVALUES");
                    await Same<HashRandomFieldRequest, HashEntriesResult>(r, p, twice, "HRANDFIELD", one, "-2");
                    await Same<MemberScanRequest, HashScanResult>(r, p, new HashScanResult { NextCursor = 0, Entries = single.Entries }, "HSCAN", one, "0");
                    await Same<MemberScanRequest, HashScanResult>(r, p, new HashScanResult { NextCursor = 0, Entries = single.Entries }, "HSCAN", one, "0", "NOVALUES");
                    await Same<MemberScanRequest, HashScanResult>(r, p, new HashScanResult(), "HSCAN", none, "0");

                    await Same<HashFieldsRequest, HashValuesResult>(r, p, new HashValuesResult { Values = new List<byte[]?> { B("v3"), null } }, "HGETDEL", k, "FIELDS", "2", "f3", "nope");
                    await Same<HashGetExRequest, HashValuesResult>(r, p, new HashValuesResult { Values = new List<byte[]?> { B("v1") } }, "HGETEX", k, "PERSIST", "FIELDS", "1", "f1");
                    await Same<HashSetExRequest, BooleanResult>(r, p, new BooleanResult { Value = false }, "HSETEX", k, "FNX", "FIELDS", "1", "f1", "x");
                    await Same<HashSetExRequest, BooleanResult>(r, p, new BooleanResult { Value = true }, "HSETEX", k, "FIELDS", "1", "g", "1");
                    await Same<HashFieldExpireRequest, HashFieldCodesResult>(r, p, new HashFieldCodesResult { Codes = new List<long> { 1, -2 } }, "HEXPIRE", k, "100", "FIELDS", "2", "f1", "nope");
                    await Same<HashFieldExpireRequest, HashFieldCodesResult>(r, p, new HashFieldCodesResult { Codes = new List<long> { 0 } }, "HEXPIRE", k, "100", "NX", "FIELDS", "1", "f1");
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    HashFieldExpiryResult ttl = new HashFieldExpiryResult
                    {
                        NowUnixMs = now,
                        Fields = new List<HashFieldExpiry>
                        {
                            new HashFieldExpiry { Exists = true, ExpiresUnixMs = now + 99500 },
                            new HashFieldExpiry { Exists = true },
                            new HashFieldExpiry { Exists = false }
                        }
                    };
                    await Same<HashFieldsRequest, HashFieldExpiryResult>(r, p, ttl, "HTTL", k, "FIELDS", "3", "f1", "f2", "nope");
                    await Same<HashFieldsRequest, HashFieldCodesResult>(r, p, new HashFieldCodesResult { Codes = new List<long> { 1, -1, -2 } }, "HPERSIST", k, "FIELDS", "3", "f1", "f2", "nope");
                    await Same<HashFieldExpireRequest, HashFieldCodesResult>(r, p, new HashFieldCodesResult { Codes = new List<long> { 1 } }, "HPEXPIREAT", k, "4102444800500", "FIELDS", "1", "f1");
                    HashFieldExpiryResult abs = new HashFieldExpiryResult
                    {
                        NowUnixMs = now,
                        Fields = new List<HashFieldExpiry> { new HashFieldExpiry { Exists = true, ExpiresUnixMs = 4102444800500 }, new HashFieldExpiry { Exists = true } }
                    };
                    await Same<HashFieldsRequest, HashFieldExpiryResult>(r, p, abs, "HEXPIRETIME", k, "FIELDS", "2", "f1", "f2");
                    await Same<HashFieldsRequest, HashFieldExpiryResult>(r, p, abs, "HPEXPIRETIME", k, "FIELDS", "2", "f1", "f2");
                    await Same<HashFieldsRequest, HashFieldExpiryResult>(r, p, new HashFieldExpiryResult { NowUnixMs = now, Fields = new List<HashFieldExpiry> { new HashFieldExpiry() } }, "HPTTL", none, "FIELDS", "1", "a");
                }
            }));
        }

        private static Task Same<TRequest, TResult>(RedisPair r, ReplyProtocolEnum p, TResult result, params string[] args) where TRequest : DataTypeRequest
        {
            return r.SameReply(p, ParserKit.Map<TRequest, TResult>(ParserKit.Parse(args), result, p), args);
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static HashFieldEntry E(string field, string value)
        {
            return new HashFieldEntry(B(field), B(value));
        }

        private static string Text(byte[] bytes)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
