namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-HSH: the hash family over RESP (per target). Every deterministic reply is a parity script against the pinned
    /// Redis in RESP2 and RESP3; events, concurrency, and budgets are cases on the target. Hash field expiry is
    /// covered by T-HFE and is not repeated here.
    /// </summary>
    public static class RespHashSuite
    {
        private const string SuiteId = "RespHash";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddCommands(cases);
            AddWrongType(cases);
            AddTargetCases(cases);
            AddBlocks(cases);
            return new TestSuiteDescriptor(SuiteId, "RESP hashes (T-HSH)", cases);
        }

        private static void P(List<TestCaseDescriptor> cases, string id, string name, string script)
        {
            cases.Add(RedisParityRunner.Case(SuiteId, id, id + ": " + name, script));
        }

        private static void AddCommands(List<TestCaseDescriptor> cases)
        {
            P(cases, "T-HSH-01", "HSET counts new fields only", @"
HSET {p}h a 1
HSET {p}h a 2 b 3
HSET {p}h a 2 b 3 c 4
HGET {p}h a
HLEN {p}h
TYPE {p}h
OBJECT ENCODING {p}h
");
            P(cases, "T-HSH-02", "HSET odd and missing arity", @"
HSET {p}h a
HSET {p}h a 1 b
HSET {p}h
EXISTS {p}h
HSET {p}h a 1 b 2 c
HGETALL {p}h
");
            P(cases, "T-HSH-03", "HSET repeats a field within one call", @"
HSET {p}h a 1 a 2
HGET {p}h a
HSET {p}h a 3 b 4 a 5
HGETALL {p}h
HLEN {p}h
");
            P(cases, "T-HSH-04", "HSET with empty fields and values", @"
HSET {p}h """" """"
HGET {p}h """"
HSTRLEN {p}h """"
HSET {p}h f """"
HGETALL {p}h
HEXISTS {p}h """"
");
            P(cases, "T-HSH-05", "HSETNX sets only a new field", @"
HSETNX {p}h a 1
HSETNX {p}h a 2
HGET {p}h a
HSETNX {p}h b 3
HGETALL {p}h
HSETNX {p}h
HSETNX {p}h a
HSETNX {p}h a 1 2
");
            P(cases, "T-HSH-06", "HGET present, missing field, missing key, arity", @"
HSET {p}h a 1
HGET {p}h a
HGET {p}h x
HGET {p}missing a
HGET {p}h
HGET {p}h a b
");
            P(cases, "T-HSH-07", "HMGET mixes present and missing fields", @"
HSET {p}h a 1 b 2
HMGET {p}h a x b a
HMGET {p}missing a b
HMGET {p}h
HMGET {p}h x
");
            P(cases, "T-HSH-08", "HMSET replies OK and checks arity", @"
HMSET {p}h a 1 b 2
HMSET {p}h a 3
HGETALL {p}h
HMSET {p}h a
HMSET {p}h a 1 b
HMSET {p}h
");
            P(cases, "T-HSH-09", "HGETALL in RESP2 and RESP3", @"
HSET {p}h z 1 a 2 m 3
HGETALL {p}h
HSET {p}h a 9
HGETALL {p}h
HGETALL {p}missing
HGETALL {p}h extra
");
            P(cases, "T-HSH-10", "HGETALL of a large hash", @"
HSET {p}h f000 v0 f001 v1 f002 v2 f003 v3 f004 v4 f005 v5 f006 v6 f007 v7 f008 v8 f009 v9 f010 v10 f011 v11 f012 v12 f013 v13 f014 v14 f015 v15 f016 v16 f017 v17 f018 v18 f019 v19 f020 v20 f021 v21 f022 v22 f023 v23 f024 v24 f025 v25 f026 v26 f027 v27 f028 v28 f029 v29 f030 v30 f031 v31 f032 v32 f033 v33 f034 v34 f035 v35 f036 v36 f037 v37 f038 v38 f039 v39 f040 v40 f041 v41 f042 v42 f043 v43 f044 v44 f045 v45 f046 v46 f047 v47 f048 v48 f049 v49 f050 v50 f051 v51 f052 v52 f053 v53 f054 v54 f055 v55 f056 v56 f057 v57 f058 v58 f059 v59 f060 v60 f061 v61 f062 v62 f063 v63 f064 v64 f065 v65 f066 v66 f067 v67 f068 v68 f069 v69 f070 v70 f071 v71 f072 v72 f073 v73 f074 v74 f075 v75 f076 v76 f077 v77 f078 v78 f079 v79 f080 v80 f081 v81 f082 v82 f083 v83 f084 v84 f085 v85 f086 v86 f087 v87 f088 v88 f089 v89 f090 v90 f091 v91 f092 v92 f093 v93 f094 v94 f095 v95 f096 v96 f097 v97 f098 v98 f099 v99 f100 v100 f101 v101 f102 v102 f103 v103 f104 v104 f105 v105 f106 v106 f107 v107 f108 v108 f109 v109 f110 v110 f111 v111 f112 v112 f113 v113 f114 v114 f115 v115 f116 v116 f117 v117 f118 v118 f119 v119 f120 v120 f121 v121 f122 v122 f123 v123 f124 v124 f125 v125 f126 v126 f127 v127 f128 v128 f129 v129
HLEN {p}h
@pairs HGETALL {p}h
@unordered HKEYS {p}h
@unordered HVALS {p}h
OBJECT ENCODING {p}h
");
            P(cases, "T-HSH-11", "HDEL counts removed fields", @"
HSET {p}h a 1 b 2 c 3 d 4
HDEL {p}h a x
HDEL {p}h b b c
HDEL {p}h a
HGETALL {p}h
HDEL {p}h
");
            P(cases, "T-HSH-12", "HDEL of the last field deletes the key", @"
HSET {p}h a 1 b 2
HDEL {p}h a b
EXISTS {p}h
TYPE {p}h
HLEN {p}h
HGETALL {p}h
HSET {p}h c 3
HDEL {p}h c
EXISTS {p}h
");
            P(cases, "T-HSH-13", "HDEL on a missing key", @"
HDEL {p}missing a
EXISTS {p}missing
");
            P(cases, "T-HSH-14", "HEXISTS", @"
HSET {p}h a 1
HEXISTS {p}h a
HEXISTS {p}h b
HEXISTS {p}missing a
HEXISTS {p}h
HEXISTS {p}h a b
");
            P(cases, "T-HSH-15", "HLEN", @"
HLEN {p}missing
HSET {p}h a 1 b 2
HLEN {p}h
HSET {p}h a 3 c 4
HLEN {p}h
HLEN {p}h x
");
            P(cases, "T-HSH-16", "HSTRLEN of strings and integer-looking values", @"
HSET {p}h s hello i 123 n -5 e 1e3 z 0 big 9223372036854775807 lead 007 sp "" 1""
HSTRLEN {p}h s
HSTRLEN {p}h i
HSTRLEN {p}h n
HSTRLEN {p}h e
HSTRLEN {p}h z
HSTRLEN {p}h big
HSTRLEN {p}h lead
HSTRLEN {p}h sp
HSTRLEN {p}h missing
HSTRLEN {p}missing f
HSTRLEN {p}h
");
            P(cases, "T-HSH-17", "HKEYS and HVALS of a small hash", @"
HSET {p}h b 2 a 1 c 3
HKEYS {p}h
HVALS {p}h
HKEYS {p}missing
HVALS {p}missing
HKEYS {p}h x
HVALS {p}h x
");
            P(cases, "T-HSH-18", "HKEYS and HVALS after updates and deletes", @"
HSET {p}h a 1 b 2 c 3 d 4
HDEL {p}h b
HSET {p}h a 10 e 5
HKEYS {p}h
HVALS {p}h
");
            P(cases, "T-HSH-19", "HINCRBY creates and increments", @"
HINCRBY {p}h n 5
HINCRBY {p}h n -7
HINCRBY {p}h n 0
HINCRBY {p}h m -3
HGETALL {p}h
HSET {p}h s 10
HINCRBY {p}h s 1
");
            P(cases, "T-HSH-20", "HINCRBY on a value that is not an integer", @"
HSET {p}h s abc f 1.5 e """" sp "" 1"" lead 01 plus +1 big 9223372036854775808
HINCRBY {p}h s 1
HINCRBY {p}h f 1
HINCRBY {p}h e 1
HINCRBY {p}h sp 1
HINCRBY {p}h lead 1
HINCRBY {p}h plus 1
HINCRBY {p}h big 1
HGETALL {p}h
");
            P(cases, "T-HSH-21", "HINCRBY with a bad increment", @"
HSET {p}h n 1
HINCRBY {p}h n x
HINCRBY {p}h n 1.5
HINCRBY {p}h n 9223372036854775808
HINCRBY {p}h n """"
HINCRBY {p}h n
HINCRBY {p}h n 1 2
HGET {p}h n
");
            P(cases, "T-HSH-22", "HINCRBY overflow in both directions", @"
HSET {p}h hi 9223372036854775806 lo -9223372036854775807
HINCRBY {p}h hi 1
HINCRBY {p}h hi 1
HGET {p}h hi
HINCRBY {p}h lo -1
HINCRBY {p}h lo -1
HGET {p}h lo
HINCRBY {p}h z 9223372036854775807
HINCRBY {p}h z -9223372036854775808
HINCRBY {p}h w -9223372036854775808
HINCRBY {p}h w -1
");
            P(cases, "T-HSH-23", "HINCRBYFLOAT formatting", @"
HINCRBYFLOAT {p}h f 10.5
HINCRBYFLOAT {p}h f 0.25
HINCRBYFLOAT {p}h f -0.75
HINCRBYFLOAT {p}h f 5.0e3
HINCRBYFLOAT {p}h g 3.0
HINCRBYFLOAT {p}h g -3
HINCRBYFLOAT {p}h e 1e2
HINCRBYFLOAT {p}h e 1.5e-1
HSET {p}h i 7
HINCRBYFLOAT {p}h i 1
HINCRBYFLOAT {p}h i 0.5
HGETALL {p}h
");
            P(cases, "T-HSH-71", "HINCRBYFLOAT adds decimals and long integers exactly, and never writes an exponent", @"
HINCRBYFLOAT {p}h a 0.1
HINCRBYFLOAT {p}h a 0.2
HSET {p}h b 10
HINCRBYFLOAT {p}h b 0.1
HINCRBYFLOAT {p}h b -10
HINCRBYFLOAT {p}h c 9223372036854775797
HINCRBYFLOAT {p}h c 10
HINCRBYFLOAT {p}h d 1e-300
HSET {p}h e 999999999999999999999
HINCRBYFLOAT {p}h e 1
HINCRBYFLOAT {p}h f 1e20
HGETALL {p}h
");
            P(cases, "T-HSH-24", "HINCRBYFLOAT errors", @"
HSET {p}h s abc n 1 sp "" 1""
HINCRBYFLOAT {p}h s 1
HINCRBYFLOAT {p}h sp 1
HINCRBYFLOAT {p}h n x
HINCRBYFLOAT {p}h n """"
HINCRBYFLOAT {p}h n nan
HINCRBYFLOAT {p}h n inf
HINCRBYFLOAT {p}h n -inf
HINCRBYFLOAT {p}h n
HGET {p}h n
");
            P(cases, "T-HSH-25", "HINCRBYFLOAT then HINCRBY on the float result", @"
HINCRBYFLOAT {p}h f 2.5
HINCRBY {p}h f 1
HINCRBYFLOAT {p}h f 0.5
HINCRBY {p}h f 1
HGET {p}h f
");
            P(cases, "T-HSH-26", "HINCRBYFLOAT keeps integers in integer form", @"
HINCRBYFLOAT {p}h f 1
HINCRBYFLOAT {p}h f 1.0
HINCRBYFLOAT {p}h f 100
HINCRBYFLOAT {p}h f -102
HINCRBYFLOAT {p}h z 0
HINCRBYFLOAT {p}h z -0.0
HGETALL {p}h
");
            P(cases, "T-HSH-27", "HINCRBYFLOAT with large and small magnitudes", @"
HINCRBYFLOAT {p}h big 1e17
HINCRBYFLOAT {p}h big 1e17
HINCRBYFLOAT {p}h small 0.0625
HINCRBYFLOAT {p}h small 0.0625
HINCRBYFLOAT {p}h neg -1.5
HINCRBYFLOAT {p}h neg -1.5
HGETALL {p}h
");
            P(cases, "T-HSH-28", "HRANDFIELD without a count", @"
HRANDFIELD {p}missing
HSET {p}h only 1
HRANDFIELD {p}h
HSET {p}h two 2
@type HRANDFIELD {p}h
");
            P(cases, "T-HSH-29", "HRANDFIELD with a count at least the size returns every field", @"
HSET {p}h a 1 b 2 c 3
@unordered HRANDFIELD {p}h 3
@unordered HRANDFIELD {p}h 10
");
            P(cases, "T-HSH-30", "HRANDFIELD with a smaller positive count", @"
HSET {p}h a 1 b 2 c 3 d 4 e 5
@len HRANDFIELD {p}h 2
@len HRANDFIELD {p}h 4
");
            P(cases, "T-HSH-31", "HRANDFIELD with a negative count repeats fields", @"
HSET {p}h only 1
HRANDFIELD {p}h -3
HSET {p}h b 2
@len HRANDFIELD {p}h -5
");
            P(cases, "T-HSH-32", "HRANDFIELD WITHVALUES with a count at least the size", @"
HSET {p}h a 1 b 2 c 3
@resp2 @pairs HRANDFIELD {p}h 5 WITHVALUES
@resp3 @unordered HRANDFIELD {p}h 5 WITHVALUES
@resp2 @pairs HRANDFIELD {p}h 3 withvalues
");
            P(cases, "T-HSH-33", "HRANDFIELD WITHVALUES with a negative count", @"
HSET {p}h only v
HRANDFIELD {p}h -2 WITHVALUES
HSET {p}h b 2
@len HRANDFIELD {p}h -4 WITHVALUES
@len HRANDFIELD {p}h 1 WITHVALUES
");
            P(cases, "T-HSH-34", "HRANDFIELD with a zero count and on a missing key", @"
HSET {p}h a 1
HRANDFIELD {p}h 0
HRANDFIELD {p}h 0 WITHVALUES
HRANDFIELD {p}missing 3
HRANDFIELD {p}missing -3
HRANDFIELD {p}missing 3 WITHVALUES
HRANDFIELD {p}missing 0
");
            P(cases, "T-HSH-35", "HRANDFIELD argument errors", @"
HSET {p}h a 1
HRANDFIELD {p}h x
HRANDFIELD {p}h 1.5
HRANDFIELD {p}h 1 VALUES
HRANDFIELD {p}h 1 WITHVALUES x
HRANDFIELD {p}missing -9223372036854775807 WITHVALUES
HRANDFIELD {p}missing -9223372036854775808
HRANDFIELD {p}missing 9223372036854775807 WITHVALUES
");
            P(cases, "T-HSH-36", "HSCAN of a small hash returns everything", @"
HSET {p}h b 2 a 1 c 3
HSCAN {p}h 0
HSCAN {p}missing 0
");
            P(cases, "T-HSH-37", "HSCAN MATCH", @"
HSET {p}h user:1 a user:2 b admin:1 c user:10 d
HSCAN {p}h 0 MATCH user:*
HSCAN {p}h 0 MATCH user:?
HSCAN {p}h 0 MATCH nothing*
HSCAN {p}h 0 MATCH *
HSCAN {p}h 0 MATCH user:[12]
");
            P(cases, "T-HSH-38", "HSCAN COUNT on a small hash", @"
HSET {p}h a 1 b 2 c 3 d 4
HSCAN {p}h 0 COUNT 1
HSCAN {p}h 0 COUNT 100
HSCAN {p}h 0 MATCH a COUNT 1
");
            P(cases, "T-HSH-39", "HSCAN NOVALUES", @"
HSET {p}h a 1 b 2 c 3
HSCAN {p}h 0 NOVALUES
HSCAN {p}h 0 MATCH b NOVALUES
HSCAN {p}h 0 NOVALUES COUNT 10
HSCAN {p}missing 0 NOVALUES
");
            P(cases, "T-HSH-40", "HSCAN argument errors", @"
HSET {p}h a 1
HSCAN {p}h x
HSCAN {p}h -1
HSCAN {p}h 0 COUNT 0
HSCAN {p}h 0 COUNT -1
HSCAN {p}h 0 COUNT x
HSCAN {p}h 0 MATCH
HSCAN {p}h 0 FOO bar
HSCAN {p}h 0 NOVALUES x
HSCAN {p}h
");
            P(cases, "T-HSH-41", "HSCAN with a cursor past the end of a small hash", @"
HSET {p}h a 1 b 2
HSCAN {p}h 5
HSCAN {p}h 18446744073709551615
HSCAN {p}h 18446744073709551616
");
            cases.Add(RespCollectionCases.Redis(SuiteId, "T-HSH-42", "T-HSH-42: HSCAN of a large hash visits every field once, with MATCH and NOVALUES", async (px, redis, p, ct) =>
            {
                List<string> args = new List<string> { "HSET", p + "h" };
                for (int i = 0; i < 600; i++)
                {
                    args.Add("f" + RespCollectionCases.S(i));
                    args.Add("v" + RespCollectionCases.S(i));
                }
                Check.Equal(await redis.CommandAsync(args.ToArray()), await px.CommandAsync(args.ToArray()), "HSET 600 fields");
                foreach (string[] options in new string[][] { new string[0], new string[] { "COUNT", "7" }, new string[] { "MATCH", "f1*" }, new string[] { "MATCH", "f2?", "COUNT", "50" }, new string[] { "NOVALUES" } })
                {
                    SortedSet<string> fromRedis = await ScanAllAsync(redis, p + "h", options);
                    SortedSet<string> fromPx = await ScanAllAsync(px, p + "h", options);
                    Check.Equal(String.Join(",", fromRedis), String.Join(",", fromPx), "HSCAN " + String.Join(" ", options));
                }
            }));
            P(cases, "T-HSH-43", "HSET then HGET round trip of numbers and text", @"
HSET {p}h i 12345 neg -12 f 3.5 big 123456789012345678901234567890 t hello
HMGET {p}h i neg f big t
HINCRBY {p}h i 1
HINCRBYFLOAT {p}h f 1
HGETALL {p}h
");
            P(cases, "T-HSH-44", "Commands on a key emptied and recreated", @"
HSET {p}h a 1
HDEL {p}h a
HINCRBY {p}h a 1
HGETALL {p}h
HSETNX {p}h2 a 1
HDEL {p}h2 a
HSETNX {p}h2 a 2
HGET {p}h2 a
");
            P(cases, "T-HSH-45", "HGETDEL removes fields and the emptied key", @"
HSET {p}h a 1 b 2 c 3
HGETDEL {p}h FIELDS 2 a x
HGETDEL {p}h FIELDS 2 b c
EXISTS {p}h
HGETDEL {p}missing FIELDS 1 a
HGETDEL {p}h FIELDS 0
HGETDEL {p}h FIELDS 2 a
HGETDEL {p}h a
");
            P(cases, "T-HSH-46", "Hash replies after RENAME and COPY", @"
HSET {p}h a 1 b 2
RENAME {p}h {p}h2
HGETALL {p}h2
COPY {p}h2 {p}h3
HSET {p}h3 c 3
HGETALL {p}h2
HGETALL {p}h3
TYPE {p}h3
");
        }

        private static void AddWrongType(List<TestCaseDescriptor> cases)
        {
            const string setup = @"
SET {p}s v
RPUSH {p}l a
SADD {p}t a
ZADD {p}z 1 a
XADD {p}x 1-1 f v
";
            const string check = @"
GET {p}s
LRANGE {p}l 0 -1
SMEMBERS {p}t
ZRANGE {p}z 0 -1 WITHSCORES
XLEN {p}x
";
            string[][] groups = new string[][]
            {
                new string[] { "HSET {k} f v", "HSETNX {k} f v" },
                new string[] { "HGET {k} f", "HMGET {k} f g" },
                new string[] { "HMSET {k} f v", "HGETALL {k}" },
                new string[] { "HDEL {k} f", "HEXISTS {k} f" },
                new string[] { "HLEN {k}", "HSTRLEN {k} f" },
                new string[] { "HKEYS {k}", "HVALS {k}" },
                new string[] { "HINCRBY {k} f 1", "HINCRBYFLOAT {k} f 1.5" },
                new string[] { "HRANDFIELD {k}", "HRANDFIELD {k} 2", "HRANDFIELD {k} -2 WITHVALUES" },
                new string[] { "HSCAN {k} 0", "HSCAN {k} 0 MATCH * COUNT 10 NOVALUES" },
                new string[] { "HGETDEL {k} FIELDS 1 f", "HGETEX {k} FIELDS 1 f", "HSETEX {k} FIELDS 1 f v" }
            };
            for (int g = 0; g < groups.Length; g++)
            {
                StringBuilder sb = new StringBuilder(setup);
                List<string> names = new List<string>();
                foreach (string command in groups[g])
                {
                    string name = command.Substring(0, command.IndexOf(' '));
                    if (!names.Contains(name)) names.Add(name);
                    foreach (string key in new string[] { "{p}s", "{p}l", "{p}t", "{p}z", "{p}x" })
                    {
                        sb.Append(command.Replace("{k}", key)).Append('\n');
                    }
                }
                sb.Append(check);
                string id = "T-HSH-" + (47 + g).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                P(cases, id, "WRONGTYPE: " + String.Join(", ", names) + " against a string, list, set, sorted set, and stream", sb.ToString());
            }

            cases.Add(RedisParityRunner.Case(SuiteId, "T-HSH-57", "T-HSH-57: Binary fields and values", RedisScript.Parse("T-HSH-57", @"
HSET {p}h ""\x00\xff"" ""\r\n\x00"" ""a\x00b"" ""\xc3\x28"" """" ""\x00""
HGET {p}h ""\x00\xff""
HGET {p}h ""a\x00b""
HSTRLEN {p}h ""\x00\xff""
HMGET {p}h """" ""a\x00b"" ""a""
HEXISTS {p}h ""a\x00""
HGETALL {p}h
HKEYS {p}h
HVALS {p}h
HINCRBY {p}h ""\x01"" 5
HDEL {p}h ""\x00\xff"" ""\x00""
HSCAN {p}h 0 MATCH ""a*""
HGETALL {p}h
")));
        }

        private static void AddTargetCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(RespCollectionCases.Resp(SuiteId, "T-HSH-58", "T-HSH-58: A 1,000,000-field hash within budget (HSET batches of 500; reads within 5 s)", async (px, p, ct) =>
            {
                string key = p + "big";
                const int total = 1000000;
                const int batch = 500;
                Stopwatch load = Stopwatch.StartNew();
                for (int start = 0; start < total; start += batch)
                {
                    List<string> args = new List<string>(2 + batch * 2) { "HSET", key };
                    for (int i = start; i < start + batch; i++)
                    {
                        args.Add("f" + RespCollectionCases.S(i));
                        args.Add("v" + RespCollectionCases.S(i));
                    }
                    Check.Equal(":" + RespCollectionCases.S(batch) + "\r\n", await px.CommandAsync(args.ToArray()), "batch from " + start);
                }
                Check.True(load.Elapsed < TimeSpan.FromSeconds(180), "load within 180 s: " + load.Elapsed);
                Stopwatch sw = Stopwatch.StartNew();
                Check.Equal(":1000000\r\n", await px.CommandAsync("HLEN", key), "HLEN");
                Check.Equal("$7\r\nv999999\r\n", await px.CommandAsync("HGET", key, "f999999"), "HGET last");
                Check.Equal("$6\r\nv12345\r\n", await px.CommandAsync("HGET", key, "f12345"), "HGET middle");
                Check.Equal(":1\r\n", await px.CommandAsync("HEXISTS", key, "f500000"), "HEXISTS");
                Check.Equal(":7\r\n", await px.CommandAsync("HSTRLEN", key, "f500000"), "HSTRLEN");
                Check.Equal(":1\r\n", await px.CommandAsync("HINCRBY", key, "n", "1"), "HINCRBY");
                Check.Equal(":1\r\n", await px.CommandAsync("HDEL", key, "n"), "HDEL");
                List<string> page = RespCollectionCases.Bulks(await px.CommandAsync("HSCAN", key, "0", "COUNT", "100"));
                Check.True(page.Count >= 1, "HSCAN page");
                Check.Equal(10, RespCollectionCases.Bulks(await px.CommandAsync("HRANDFIELD", key, "10")).Count, "HRANDFIELD 10");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), "point reads within 5 s: " + sw.Elapsed);
                sw.Restart();
                Check.Equal(":1\r\n", await px.CommandAsync("DEL", key), "DEL");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(30), "DEL within 30 s: " + sw.Elapsed);
            }));

            cases.Add(RespCollectionCases.Engine(SuiteId, "T-HSH-59", "T-HSH-59: Hash writes publish Modified with the Redis event name, and the last HDEL publishes Deleted", async (engine, context, stack, ct) =>
            {
                using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                {
                    string[][] steps = new string[][]
                    {
                        new string[] { "hset", "HSET", "h", "a", "1", "b", "2" },
                        new string[] { "hset", "HSETNX", "h", "c", "3" },
                        new string[] { "hset", "HMSET", "h", "d", "4" },
                        new string[] { "hincrby", "HINCRBY", "h", "a", "5" },
                        new string[] { "hincrbyfloat", "HINCRBYFLOAT", "h", "b", "0.5" },
                        new string[] { "hdel", "HDEL", "h", "c" }
                    };
                    foreach (string[] step in steps)
                    {
                        string[] args = new string[step.Length - 1];
                        Array.Copy(step, 1, args, 0, args.Length);
                        RespCollectionCases.Ok(await EngineScript.ExecuteAsync(engine, context, args, ct));
                        ObjectEvent? evt = await RespCollectionCases.NextAsync(sub, ObjectEventTypeEnum.Modified, step[0]);
                        Check.NotNull(evt, "Modified " + step[0] + " after " + step[1]);
                        Check.Equal("h", evt!.Key, "event key");
                    }
                    Check.Equal(":0\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "HSETNX", "h", "a", "9" }, ct), "HSETNX on an existing field");
                    Check.Equal(":0\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "HDEL", "h", "nosuch" }, ct), "HDEL of a missing field");
                    Check.Equal(":3\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "HDEL", "h", "a", "b", "d" }, ct), "HDEL the rest");
                    ObjectEvent? hdel = await RespCollectionCases.NextAsync(sub, ObjectEventTypeEnum.Modified, "hdel");
                    Check.NotNull(hdel, "Modified hdel for the last fields (no event for the no-op writes before it)");
                    ObjectEvent? deleted = await RespCollectionCases.NextAsync(sub, ObjectEventTypeEnum.Deleted, null);
                    Check.NotNull(deleted, "Deleted when the last field goes");
                }
            }));

            cases.Add(RespCollectionCases.Resp(SuiteId, "T-HSH-60", "T-HSH-60: hset, hdel, and hincrby keyspace notifications are delivered", async (px, p, ct) =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 9, "KEh", ct).ConfigureAwait(false))
                {
                    string h = p + "h";
                    Check.Equal("KS " + h + " hset | KE hset " + h, String.Join(" | ", await probe.RunAsync("HSET", h, "a", "1", "b", "2").ConfigureAwait(false)), "HSET");
                    Check.Equal("KS " + h + " hincrby | KE hincrby " + h, String.Join(" | ", await probe.RunAsync("HINCRBY", h, "a", "5").ConfigureAwait(false)), "HINCRBY");
                    Check.Equal("KS " + h + " hdel | KE hdel " + h, String.Join(" | ", await probe.RunAsync("HDEL", h, "a").ConfigureAwait(false)), "HDEL");
                    Check.Equal(String.Empty, String.Join(" | ", await probe.RunAsync("HDEL", h, "nosuch").ConfigureAwait(false)), "a no-op HDEL is silent");
                    Check.Equal("KS " + h + " hdel | KE hdel " + h, String.Join(" | ", await probe.RunAsync("HDEL", h, "b").ConfigureAwait(false)), "HDEL of the last field (del is a generic event, not in class h)");
                }
            }));

            cases.Add(RespCollectionCases.Resp(SuiteId, "T-HSH-61", "T-HSH-61: 200 connections HINCRBY one field, 3 each (and 16 workers on 2N in Durable)", async (px, p, ct) =>
            {
                List<RawResp> clients = await RespCollectionCases.ConnectManyAsync(200, ct);
                try
                {
                    await RespCollectionCases.ParallelAsync(200, async i =>
                    {
                        for (int j = 0; j < 3; j++) RespCollectionCases.Ok(await RespCollectionCases.SendAsync(clients[i], "HINCRBY", p + "h", "n", "1"));
                        RespCollectionCases.Ok(await RespCollectionCases.SendAsync(clients[i], "HINCRBY", p + "h", "c" + RespCollectionCases.S(i % 20), "-1"));
                    });
                }
                finally
                {
                    foreach (RawResp c in clients) c.Dispose();
                }
                Check.Equal("$3\r\n600\r\n", await px.CommandAsync("HGET", p + "h", "n"), "HINCRBY total");
                Check.Equal("$3\r\n-10\r\n", await px.CommandAsync("HGET", p + "h", "c7"), "per-field totals");
                Check.Equal(":21\r\n", await px.CommandAsync("HLEN", p + "h"), "fields");

                if (TestTarget.Current == TestTargetEnum.Durable)
                {
                    await RespCollectionCases.TwoNodesAsync(async (run, token) =>
                    {
                        await RespCollectionCases.ParallelAsync(16, async i =>
                        {
                            for (int j = 0; j < 25; j++) RespCollectionCases.Ok(await run(i, new string[] { "HINCRBY", "h", "n", "1" }));
                        });
                        Check.Equal("$3\r\n400\r\n", await run(1, new string[] { "HGET", "h", "n" }), "2N HINCRBY total");
                    }, ct);
                }
            }));

            cases.Add(RespCollectionCases.Resp(SuiteId, "T-HSH-62", "T-HSH-62: HGETALL is never torn under concurrent HSET", async (px, p, ct) =>
            {
                string key = p + "h";
                const int fields = 50;
                List<RawResp> clients = await RespCollectionCases.ConnectManyAsync(8, ct);
                ConcurrentBag<string> problems = new ConcurrentBag<string>();
                try
                {
                    await RespCollectionCases.ParallelAsync(8, async i =>
                    {
                        for (int round = 0; round < 40; round++)
                        {
                            if (i < 4)
                            {
                                string value = "w" + RespCollectionCases.S(i) + "r" + RespCollectionCases.S(round);
                                List<string> args = new List<string> { "HSET", key };
                                for (int f = 0; f < fields; f++)
                                {
                                    args.Add("f" + RespCollectionCases.S(f));
                                    args.Add(value);
                                }
                                RespCollectionCases.Ok(await RespCollectionCases.SendAsync(clients[i], args.ToArray()));
                            }
                            else
                            {
                                List<string> items = RespCollectionCases.Bulks(await RespCollectionCases.SendAsync(clients[i], "HGETALL", key));
                                if (items.Count == 0) continue;
                                if (items.Count != fields * 2) problems.Add("count " + items.Count);
                                HashSet<string> values = new HashSet<string>(StringComparer.Ordinal);
                                for (int k = 1; k < items.Count; k += 2) values.Add(items[k]);
                                if (values.Count != 1) problems.Add("torn: " + String.Join(",", values));
                            }
                        }
                    });
                }
                finally
                {
                    foreach (RawResp c in clients) c.Dispose();
                }
                Check.Equal(0, problems.Count, "no torn reads: " + String.Join("; ", problems));
            }));
        }

        private static void AddBlocks(List<TestCaseDescriptor> cases)
        {
            P(cases, "T-HSH-63", "Parity block: a user profile", @"
HSET {p}user:1 name Ada email ada@example.com visits 0
HINCRBY {p}user:1 visits 1
HINCRBY {p}user:1 visits 1
HSETNX {p}user:1 name Grace
HSETNX {p}user:1 created 2026
HMGET {p}user:1 name visits created missing
HGETALL {p}user:1
HSTRLEN {p}user:1 email
HDEL {p}user:1 email
HEXISTS {p}user:1 email
HKEYS {p}user:1
HVALS {p}user:1
HLEN {p}user:1
EXPIRE {p}user:1 100
@near=1 TTL {p}user:1
HSET {p}user:1 name Ada2
@near=1 TTL {p}user:1
DEL {p}user:1
HGETALL {p}user:1
");
            P(cases, "T-HSH-64", "Parity block: counters", @"
HINCRBY {p}c a 1
HINCRBY {p}c b 10
HINCRBY {p}c a -5
HINCRBYFLOAT {p}c f 1.25
HINCRBYFLOAT {p}c f 1.25
HINCRBY {p}c f 1
HINCRBYFLOAT {p}c a 0.5
HINCRBY {p}c a 1
HSET {p}c a 9223372036854775807
HINCRBY {p}c a 1
HGETALL {p}c
@len HRANDFIELD {p}c -1
@len HRANDFIELD {p}c 1
");
            P(cases, "T-HSH-65", "Parity block: growth past the small encoding", @"
HSET {p}g a 1
OBJECT ENCODING {p}g
HSET {p}g long xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
OBJECT ENCODING {p}g
HGET {p}g long
HSTRLEN {p}g long
HDEL {p}g long
OBJECT ENCODING {p}g
HGETALL {p}g
");
            P(cases, "T-HSH-66", "Parity block: errors leave the hash unchanged", @"
HSET {p}e a 1 b x
HINCRBY {p}e b 1
HINCRBYFLOAT {p}e b 1
HINCRBY {p}e a x
HSET {p}e c
HMSET {p}e c 1 d
HGETALL {p}e
HLEN {p}e
");
            P(cases, "T-HSH-67", "Parity block: deletes and recreation in a sequence", @"
HSET {p}d a 1 b 2 c 3
HDEL {p}d a
HSET {p}d a 4
HGETALL {p}d
HDEL {p}d a b c
EXISTS {p}d
HSET {p}d z 0
HGETALL {p}d
HGETDEL {p}d FIELDS 1 z
EXISTS {p}d
HMSET {p}d x 1 y 2
HSCAN {p}d 0
HSCAN {p}d 0 NOVALUES
");
            P(cases, "T-HSH-68", "Parity block: case and type of keys", @"
HSET {p}k A 1 a 2
HGET {p}k A
HGET {p}k a
HSET {p}k 1 one 01 zero-one
HGET {p}k 1
HGET {p}k 01
HKEYS {p}k
TYPE {p}k
OBJECT ENCODING {p}k
hset {p}k lower 1
HgEt {p}k lower
");
            P(cases, "T-HSH-69", "Parity block: numbers as fields and values", @"
HSET {p}n 0 0 -1 -1 3.5 3.5 1e10 1e10 9223372036854775807 9223372036854775807
HGETALL {p}n
HINCRBY {p}n 0 -1
HINCRBY {p}n -1 -1
HINCRBYFLOAT {p}n 3.5 0.5
HINCRBYFLOAT {p}n 1e10 1
HINCRBY {p}n 9223372036854775807 -1
HGETALL {p}n
");

            cases.Add(new TestCaseDescriptor(SuiteId, "T-HSH-70", "T-HSH-70: A hash envelope written through REST reads back over RESP", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string key = "hsh70" + Guid.NewGuid().ToString("N").Substring(0, 10);
                using (RawResp resp = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await resp.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    await resp.CommandAsync("SET", key + ":probe", "1").ConfigureAwait(false);
                    string container = server.Settings!.Resp.ContainerPrefix + "9";
                    try
                    {
                        await DataTypeApi.PutEnvelopeAsync(container, key, "{\"Type\":\"Hash\",\"Value\":{\"name\":\"ada\",\"lang\":\"en\"}}", 201, ct).ConfigureAwait(false);
                        Check.Equal("hash", Unquote(await resp.CommandAsync("TYPE", key).ConfigureAwait(false)), "TYPE over RESP");
                        Check.Equal("ada", Unquote(await resp.CommandAsync("HGET", key, "name").ConfigureAwait(false)), "HGET over RESP");
                        Check.Equal("2", Unquote(await resp.CommandAsync("HLEN", key).ConfigureAwait(false)), "HLEN over RESP");
                    }
                    finally
                    {
                        await resp.CommandAsync("DEL", key, key + ":probe").ConfigureAwait(false);
                    }
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));
        }

        private static string Unquote(string raw)
        {
            // Raw RESP: +simple, :integer, or $len then the bulk payload.
            string[] lines = raw.Split("\r\n");
            if (lines.Length == 0 || lines[0].Length == 0) return String.Empty;
            if (lines[0][0] == '$') return lines.Length > 1 ? lines[1] : String.Empty;
            return lines[0].Substring(1);
        }

        private static async Task<SortedSet<string>> ScanAllAsync(RawResp client, string key, string[] options)
        {
            SortedSet<string> seen = new SortedSet<string>(StringComparer.Ordinal);
            string cursor = "0";
            int guard = 0;
            do
            {
                List<string> args = new List<string> { "HSCAN", key, cursor };
                args.AddRange(options);
                List<string> items = RespCollectionCases.Bulks(await client.CommandAsync(args.ToArray()));
                cursor = items[0];
                for (int i = 1; i < items.Count; i++) seen.Add(items[i]);
                guard++;
                Check.True(guard < 10000, "HSCAN terminates");
            }
            while (cursor != "0");
            return seen;
        }
    }
}
