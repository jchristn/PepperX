namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using Touchstone.Core;

    /// <summary>
    /// T-ZST: the sorted-set family over RESP (per target). Parity scripts run against the pinned Redis and the
    /// current target under RESP2 and RESP3. Memory-only and Durable-only cases skip on the other target; the
    /// command endpoint cases wait for M13.
    /// </summary>
    public static class RespSortedSetSuite
    {
        private const string SuiteId = "RespSortedSets";

        /// <summary>
        /// Build the suite for a target (Memory-only and Durable-only cases skip on the other one).
        /// </summary>
        /// <param name="target">Target the suite is built for.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target = TestTargetEnum.Durable)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-ZST-01 to 13: ZADD.
            cases.Add(P("T-ZST-01", "ZADD counts new members", @"
ZADD {p}z 1 a 2 b
ZADD {p}z 3 a 4 c
ZADD {p}z 1 a 1 a
ZRANGE {p}z 0 -1 WITHSCORES
ZADD {p}z 1
ZADD {p}z 1 a 2
"));
            cases.Add(P("T-ZST-02", "ZADD NX adds only new members", @"
ZADD {p}z 1 a
ZADD {p}z NX 5 a 2 b
ZRANGE {p}z 0 -1 WITHSCORES
ZADD {p}z nx 3 c
"));
            cases.Add(P("T-ZST-03", "ZADD XX updates only existing members", @"
ZADD {p}z 1 a
ZADD {p}z XX 5 a 2 b
ZRANGE {p}z 0 -1 WITHSCORES
ZADD {p}missing XX 1 a
EXISTS {p}missing
"));
            cases.Add(P("T-ZST-04", "ZADD GT", @"
ZADD {p}z 5 a 5 b
ZADD {p}z GT CH 3 a 7 b 1 c
ZRANGE {p}z 0 -1 WITHSCORES
ZADD {p}z GT XX CH 10 a 0 c
ZRANGE {p}z 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-05", "ZADD LT", @"
ZADD {p}z 5 a 5 b
ZADD {p}z LT CH 3 a 7 b 9 c
ZRANGE {p}z 0 -1 WITHSCORES
ZADD {p}z LT XX CH 1 c
ZRANGE {p}z 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-06", "ZADD CH counts changed members", @"
ZADD {p}z 1 a 2 b
ZADD {p}z CH 1 a 3 b 4 c
ZADD {p}z CH 1 a
ZADD {p}z ch 9 a
"));
            cases.Add(P("T-ZST-07", "ZADD INCR", @"
ZADD {p}z INCR 5 a
ZADD {p}z INCR 2.5 a
ZADD {p}z INCR -10 a
ZADD {p}z INCR 0 b
ZSCORE {p}z a
"));
            cases.Add(P("T-ZST-08", "ZADD INCR with NX, XX, GT, and LT can reply nil", @"
ZADD {p}z 5 a
ZADD {p}z NX INCR 1 a
ZADD {p}z XX INCR 1 b
ZADD {p}z XX INCR 1 a
ZADD {p}z GT INCR -1 a
ZADD {p}z LT INCR 1 a
ZADD {p}z LT INCR -1 a
ZSCORE {p}z a
"));
            cases.Add(P("T-ZST-09", "ZADD NX with XX is an error", @"
ZADD {p}z NX XX 1 a
ZADD {p}z XX NX 1 a
EXISTS {p}z
"));
            cases.Add(P("T-ZST-10", "ZADD GT, LT, and NX combinations are errors", @"
ZADD {p}z GT LT 1 a
ZADD {p}z NX GT 1 a
ZADD {p}z NX LT 1 a
ZADD {p}z GT NX 1 a
EXISTS {p}z
"));
            cases.Add(P("T-ZST-11", "ZADD INCR with several pairs and syntax errors", @"
ZADD {p}z INCR 1 a 2 b
ZADD {p}z FOO 1 a
ZADD {p}z 1 a 2
ZADD {p}z CH
ZADD {p}z abc a
ZADD {p}z 1 a x b
EXISTS {p}z
"));
            cases.Add(P("T-ZST-12", "nan scores are refused", @"
ZADD {p}z nan a
ZADD {p}z NaN a
ZADD {p}z inf a
ZADD {p}z INCR -inf a
ZINCRBY {p}z +inf a
ZINCRBY {p}z nan a
ZSCORE {p}z a
"));
            cases.Add(P("T-ZST-13", "Infinite scores", @"
ZADD {p}z inf a -inf b +inf c 0 d -Infinity e
ZRANGE {p}z 0 -1 WITHSCORES
ZSCORE {p}z a
ZSCORE {p}z b
ZRANGEBYSCORE {p}z -inf +inf WITHSCORES
ZCOUNT {p}z (-inf (+inf
ZADD {p}z 1e308 f -1e308 g 1.7976931348623157e308 h
ZRANGE {p}z 0 -1 WITHSCORES
"));

            // T-ZST-14 to 16: ZINCRBY.
            cases.Add(P("T-ZST-14", "ZINCRBY", @"
ZINCRBY {p}z 1 a
ZINCRBY {p}z 2.5 a
ZINCRBY {p}z -0.5 a
ZINCRBY {p}z 1e3 b
ZRANGE {p}z 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-15", "ZINCRBY formatting of fractions and large values", @"
ZINCRBY {p}z 0.1 a
ZINCRBY {p}z 0.2 a
ZINCRBY {p}z 1e20 b
ZINCRBY {p}z 123456789.123456789 c
ZINCRBY {p}z -1e-5 d
ZRANGE {p}z 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-16", "ZINCRBY errors", @"
ZINCRBY {p}z abc a
ZINCRBY {p}z 1
ZADD {p}z inf a
ZINCRBY {p}z -inf a
ZSCORE {p}z a
SET {p}s x
ZINCRBY {p}s 1 a
"));

            // T-ZST-17 to 20.
            cases.Add(P("T-ZST-17", "ZREM counts removed members and deletes the key with the last one", @"
ZADD {p}z 1 a 2 b 3 c
ZREM {p}z a x a
ZREM {p}z b c
EXISTS {p}z
ZREM {p}missing a
ZREM {p}z
"));
            cases.Add(P("T-ZST-18", "ZCARD", @"
ZCARD {p}missing
ZADD {p}z 1 a 2 b
ZCARD {p}z
ZCARD {p}z x
"));
            cases.Add(P("T-ZST-19", "ZSCORE", @"
ZADD {p}z 1.5 a 0 b -2 c
ZSCORE {p}z a
ZSCORE {p}z b
ZSCORE {p}z c
ZSCORE {p}z x
ZSCORE {p}missing a
ZSCORE {p}z
"));
            cases.Add(P("T-ZST-20", "ZMSCORE", @"
ZADD {p}z 1 a 2.25 b
ZMSCORE {p}z a x b
ZMSCORE {p}missing a b
ZMSCORE {p}z
"));

            // T-ZST-21 to 26: ranks.
            cases.Add(P("T-ZST-21", "ZRANK", @"
ZADD {p}z 1 a 2 b 3 c
ZRANK {p}z a
ZRANK {p}z c
ZRANK {p}z x
ZRANK {p}missing a
"));
            cases.Add(P("T-ZST-22", "ZREVRANK", @"
ZADD {p}z 1 a 2 b 3 c
ZREVRANK {p}z a
ZREVRANK {p}z c
ZREVRANK {p}z x
"));
            cases.Add(P("T-ZST-23", "ZRANK WITHSCORE", @"
ZADD {p}z 1.5 a 2 b
ZRANK {p}z a WITHSCORE
ZRANK {p}z b withscore
ZRANK {p}z x WITHSCORE
ZRANK {p}missing a WITHSCORE
"));
            cases.Add(P("T-ZST-24", "ZREVRANK WITHSCORE", @"
ZADD {p}z 1.5 a 2 b inf c
ZREVRANK {p}z a WITHSCORE
ZREVRANK {p}z c WITHSCORE
ZREVRANK {p}z x WITHSCORE
"));
            cases.Add(P("T-ZST-25", "Ranks of a 200-member set", RankScript()));
            cases.Add(P("T-ZST-26", "Rank syntax errors", @"
ZADD {p}z 1 a
ZRANK {p}z a WITHSCORES
ZRANK {p}z a WITHSCORE x
ZREVRANK {p}z a FOO
ZRANK {p}z
"));
            cases.Add(P("T-ZST-27", "Equal scores order by member bytes", @"
ZADD {p}z 1 b 1 a 1 c 1 B 1 aa 0 z 2 0
ZRANGE {p}z 0 -1 WITHSCORES
ZREVRANGE {p}z 0 -1
ZRANK {p}z aa
ZRANGEBYSCORE {p}z 1 1
ZADD {p}z 1 """"
ZRANGE {p}z 0 -1
"));

            // T-ZST-28 to 35: ZCOUNT and ZLEXCOUNT.
            cases.Add(P("T-ZST-28", "ZCOUNT inclusive bounds", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZCOUNT {p}z 2 3
ZCOUNT {p}z 0 10
ZCOUNT {p}z 3 2
ZCOUNT {p}z 4 4
"));
            cases.Add(P("T-ZST-29", "ZCOUNT exclusive bounds", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZCOUNT {p}z (1 3
ZCOUNT {p}z 1 (3
ZCOUNT {p}z (1 (2
ZCOUNT {p}z (2 (2
"));
            cases.Add(P("T-ZST-30", "ZCOUNT infinite bounds", @"
ZADD {p}z -inf a 1 b inf c
ZCOUNT {p}z -inf +inf
ZCOUNT {p}z (-inf (+inf
ZCOUNT {p}z -inf -inf
ZCOUNT {p}z +inf inf
ZCOUNT {p}missing -inf +inf
"));
            cases.Add(P("T-ZST-31", "ZCOUNT invalid bounds", @"
ZADD {p}z 1 a
ZCOUNT {p}z a 1
ZCOUNT {p}z 1 (
ZCOUNT {p}z [1 2
ZCOUNT {p}z nan 1
ZCOUNT {p}z (nan 1
ZCOUNT {p}z
"));
            cases.Add(P("T-ZST-32", "ZLEXCOUNT open bounds", @"
ZADD {p}z 0 a 0 b 0 c 0 d
ZLEXCOUNT {p}z - +
ZLEXCOUNT {p}z + -
ZLEXCOUNT {p}z - -
ZLEXCOUNT {p}missing - +
"));
            cases.Add(P("T-ZST-33", "ZLEXCOUNT inclusive and exclusive bounds", @"
ZADD {p}z 0 a 0 b 0 c 0 d 0 bb
ZLEXCOUNT {p}z [b [c
ZLEXCOUNT {p}z (b [c
ZLEXCOUNT {p}z (b (c
ZLEXCOUNT {p}z [bb +
ZLEXCOUNT {p}z - (b
ZLEXCOUNT {p}z [ [z
"));
            cases.Add(P("T-ZST-34", "ZLEXCOUNT invalid bounds", @"
ZADD {p}z 0 a
ZLEXCOUNT {p}z a [b
ZLEXCOUNT {p}z [a b
ZLEXCOUNT {p}z """" +
ZLEXCOUNT {p}z
"));
            cases.Add(P("T-ZST-35", "ZLEXCOUNT on mixed scores", @"
ZADD {p}z 0 a 0 b 1 c 0 d
ZLEXCOUNT {p}z - +
ZLEXCOUNT {p}z [a [b
"));

            // T-ZST-36 to 45: ZRANGE.
            cases.Add(P("T-ZST-36", "ZRANGE by index", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGE {p}z 0 1
ZRANGE {p}z 1 2
ZRANGE {p}z 2 100
ZRANGE {p}z 3 1
ZRANGE {p}z 10 20
ZRANGE {p}missing 0 -1
"));
            cases.Add(P("T-ZST-37", "ZRANGE with negative indexes", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGE {p}z -2 -1
ZRANGE {p}z -100 1
ZRANGE {p}z 0 -100
ZRANGE {p}z -1 -2
"));
            cases.Add(P("T-ZST-38", "ZRANGE WITHSCORES in RESP2 and RESP3", @"
ZADD {p}z 1 a 2.5 b -3 c
ZRANGE {p}z 0 -1 WITHSCORES
ZRANGE {p}z 0 0 withscores
ZRANGE {p}missing 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-39", "ZRANGE REV", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGE {p}z 0 1 REV
ZRANGE {p}z 0 -1 REV WITHSCORES
ZRANGE {p}z -1 -1 REV
"));
            cases.Add(P("T-ZST-40", "ZRANGE BYSCORE", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGE {p}z 2 3 BYSCORE
ZRANGE {p}z (1 +inf BYSCORE WITHSCORES
ZRANGE {p}z -inf (3 BYSCORE
ZRANGE {p}z 5 10 BYSCORE
"));
            cases.Add(P("T-ZST-41", "ZRANGE BYSCORE REV", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGE {p}z 3 2 BYSCORE REV
ZRANGE {p}z +inf (1 BYSCORE REV WITHSCORES
ZRANGE {p}z 2 3 BYSCORE REV
"));
            cases.Add(P("T-ZST-42", "ZRANGE BYLEX", @"
ZADD {p}z 0 a 0 b 0 c 0 d
ZRANGE {p}z [b [c BYLEX
ZRANGE {p}z - + BYLEX
ZRANGE {p}z (a (d BYLEX
ZRANGE {p}z [z + BYLEX
"));
            cases.Add(P("T-ZST-43", "ZRANGE BYLEX REV", @"
ZADD {p}z 0 a 0 b 0 c 0 d
ZRANGE {p}z [c [b BYLEX REV
ZRANGE {p}z + - BYLEX REV
ZRANGE {p}z - + BYLEX REV
"));
            cases.Add(P("T-ZST-44", "ZRANGE LIMIT", @"
ZADD {p}z 1 a 2 b 3 c 4 d 5 e
ZRANGE {p}z -inf +inf BYSCORE LIMIT 1 2
ZRANGE {p}z -inf +inf BYSCORE LIMIT 1 -1
ZRANGE {p}z +inf -inf BYSCORE REV LIMIT 0 2 WITHSCORES
ZRANGE {p}z - + BYLEX LIMIT 3 10
ZRANGE {p}z - + BYLEX LIMIT 10 1
ZRANGE {p}z -inf +inf BYSCORE LIMIT -1 2
ZRANGE {p}z -inf +inf BYSCORE LIMIT 0 0
"));
            cases.Add(P("T-ZST-45", "ZRANGE illegal combinations", @"
ZADD {p}z 1 a
ZRANGE {p}z 0 -1 LIMIT 0 1
ZRANGE {p}z - + BYLEX WITHSCORES
ZRANGE {p}z 0 1 BYSCORE BYLEX
ZRANGE {p}z 0 1 LIMIT 0
ZRANGE {p}z a b
ZRANGE {p}z 0 1 BYLEX
ZRANGE {p}z a 1 BYSCORE
ZRANGE {p}z 0 1 FOO
ZRANGE {p}z 0
"));

            // T-ZST-46 to 50: legacy range commands.
            cases.Add(P("T-ZST-46", "ZREVRANGE", @"
ZADD {p}z 1 a 2 b 3 c
ZREVRANGE {p}z 0 -1
ZREVRANGE {p}z 0 0 WITHSCORES
ZREVRANGE {p}z 0 1 LIMIT 0 1
ZREVRANGE {p}z 0 1 FOO
"));
            cases.Add(P("T-ZST-47", "ZRANGEBYSCORE", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGEBYSCORE {p}z 2 4
ZRANGEBYSCORE {p}z (2 4 WITHSCORES
ZRANGEBYSCORE {p}z -inf +inf LIMIT 1 2
ZRANGEBYSCORE {p}z -inf +inf WITHSCORES LIMIT 2 5
ZRANGEBYSCORE {p}z 4 2
ZRANGEBYSCORE {p}z 1 2 LIMIT 0
ZRANGEBYSCORE {p}z x 2
"));
            cases.Add(P("T-ZST-48", "ZREVRANGEBYSCORE", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZREVRANGEBYSCORE {p}z 4 2
ZREVRANGEBYSCORE {p}z +inf (2 WITHSCORES
ZREVRANGEBYSCORE {p}z +inf -inf LIMIT 1 1
ZREVRANGEBYSCORE {p}z 2 4
"));
            cases.Add(P("T-ZST-49", "ZRANGEBYLEX", @"
ZADD {p}z 0 a 0 b 0 c 0 d
ZRANGEBYLEX {p}z [b +
ZRANGEBYLEX {p}z - + LIMIT 1 2
ZRANGEBYLEX {p}z (a [c
ZRANGEBYLEX {p}z b c
ZRANGEBYLEX {p}z - + WITHSCORES
"));
            cases.Add(P("T-ZST-50", "ZREVRANGEBYLEX", @"
ZADD {p}z 0 a 0 b 0 c 0 d
ZREVRANGEBYLEX {p}z + [b
ZREVRANGEBYLEX {p}z + - LIMIT 1 2
ZREVRANGEBYLEX {p}z [c (a
ZREVRANGEBYLEX {p}z - +
"));

            // T-ZST-51 and 52: ZRANGESTORE.
            cases.Add(P("T-ZST-51", "ZRANGESTORE forms", @"
ZADD {p}z 1 a 2 b 3 c 4 d
ZRANGESTORE {p}d {p}z 1 2
ZRANGE {p}d 0 -1 WITHSCORES
ZRANGESTORE {p}d {p}z (1 +inf BYSCORE LIMIT 0 2
ZRANGE {p}d 0 -1 WITHSCORES
ZRANGESTORE {p}d {p}z [d - BYLEX REV
ZRANGE {p}d 0 -1 WITHSCORES
ZRANGESTORE {p}d {p}z 0 -1 REV
ZRANGE {p}d 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-52", "ZRANGESTORE overwrites any type and deletes on an empty result", @"
ZADD {p}z 1 a 2 b
SET {p}d x
ZRANGESTORE {p}d {p}z 0 0
TYPE {p}d
ZRANGESTORE {p}d {p}z 5 10
EXISTS {p}d
LPUSH {p}l x
ZRANGESTORE {p}l {p}missing 0 -1
EXISTS {p}l
ZRANGESTORE {p}d {p}z 0 -1 WITHSCORES
ZRANGESTORE {p}d {p}z
"));

            // T-ZST-53 to 55: remove ranges.
            cases.Add(P("T-ZST-53", "ZREMRANGEBYRANK", @"
ZADD {p}z 1 a 2 b 3 c 4 d 5 e
ZREMRANGEBYRANK {p}z 0 1
ZRANGE {p}z 0 -1
ZREMRANGEBYRANK {p}z -1 -1
ZREMRANGEBYRANK {p}z 5 10
ZREMRANGEBYRANK {p}z 0 -1
EXISTS {p}z
ZREMRANGEBYRANK {p}z a 1
"));
            cases.Add(P("T-ZST-54", "ZREMRANGEBYSCORE", @"
ZADD {p}z 1 a 2 b 3 c 4 d 5 e
ZREMRANGEBYSCORE {p}z (1 3
ZRANGE {p}z 0 -1
ZREMRANGEBYSCORE {p}z 10 20
ZREMRANGEBYSCORE {p}z -inf +inf
EXISTS {p}z
ZREMRANGEBYSCORE {p}z x 1
"));
            cases.Add(P("T-ZST-55", "ZREMRANGEBYLEX", @"
ZADD {p}z 0 a 0 b 0 c 0 d
ZREMRANGEBYLEX {p}z [b (d
ZRANGE {p}z 0 -1
ZREMRANGEBYLEX {p}z - +
EXISTS {p}z
ZREMRANGEBYLEX {p}z a b
"));

            // T-ZST-56 to 61: pops.
            cases.Add(P("T-ZST-56", "ZPOPMIN", @"
ZADD {p}z 1 a 2 b 3 c
ZPOPMIN {p}z
ZPOPMIN {p}z 1
ZPOPMIN {p}z 5
EXISTS {p}z
ZPOPMIN {p}z
ZPOPMIN {p}missing 3
"));
            cases.Add(P("T-ZST-57", "ZPOPMAX", @"
ZADD {p}z 1 a 2 b 3 c
ZPOPMAX {p}z
ZPOPMAX {p}z 2
EXISTS {p}z
ZPOPMAX {p}missing
"));
            cases.Add(P("T-ZST-58", "Pop counts and errors", @"
ZADD {p}z 1 a 2 b
ZPOPMIN {p}z 0
ZPOPMIN {p}z -1
ZPOPMAX {p}z x
ZPOPMIN {p}z 1 2
ZCARD {p}z
"));
            cases.Add(P("T-ZST-59", "ZMPOP MIN and MAX", @"
ZADD {p}a 1 x 2 y 3 z
ZMPOP 1 {p}a MIN
ZMPOP 2 {p}missing {p}a MAX
ZMPOP 1 {p}missing MIN
ZADD {p}b 5 m
ZMPOP 2 {p}a {p}b MIN
"));
            cases.Add(P("T-ZST-60", "ZMPOP with COUNT", @"
ZADD {p}a 1 x 2 y 3 z
ZMPOP 1 {p}a MIN COUNT 2
ZMPOP 1 {p}a MAX COUNT 10
EXISTS {p}a
"));
            cases.Add(P("T-ZST-61", "ZMPOP errors", @"
ZADD {p}a 1 x
ZMPOP 0 {p}a MIN
ZMPOP 2 {p}a MIN
ZMPOP 1 {p}a FOO
ZMPOP 1 {p}a MIN COUNT 0
ZMPOP 1 {p}a MIN COUNT -1
ZMPOP 1 {p}a MIN COUNT 1 COUNT 2
ZMPOP 1 {p}a MIN FOO 1
ZMPOP 1 {p}a
ZMPOP x {p}a MIN
"));

            // T-ZST-62 to 65: ZRANDMEMBER.
            cases.Add(P("T-ZST-62", "ZRANDMEMBER without a count", @"
ZADD {p}z 1 only
ZRANDMEMBER {p}z
ZADD {p}y 1 a 2 b
@type ZRANDMEMBER {p}y
ZRANDMEMBER {p}missing
"));
            cases.Add(P("T-ZST-63", "ZRANDMEMBER with a positive count", @"
ZADD {p}z 1 a 2 b 3 c
@len ZRANDMEMBER {p}z 2
@unordered ZRANDMEMBER {p}z 3
@unordered ZRANDMEMBER {p}z 30
ZRANDMEMBER {p}z 0
ZRANDMEMBER {p}missing 3
"));
            cases.Add(P("T-ZST-64", "ZRANDMEMBER with a negative count", @"
ZADD {p}z 1 a 2 b 3 c
@len ZRANDMEMBER {p}z -5
ZADD {p}one 1 x
ZRANDMEMBER {p}one -3
ZRANDMEMBER {p}missing -3
"));
            cases.Add(P("T-ZST-65", "ZRANDMEMBER WITHSCORES and errors", @"
ZADD {p}one 2.5 x
ZRANDMEMBER {p}one 1 WITHSCORES
ZRANDMEMBER {p}one -2 WITHSCORES
ZRANDMEMBER {p}one 5 WITHSCORES
ZADD {p}z 1 a 2 b 3 c
@len ZRANDMEMBER {p}z 2 WITHSCORES
ZRANDMEMBER {p}z x
ZRANDMEMBER {p}z 1 FOO
ZRANDMEMBER {p}missing 1 WITHSCORES
"));

            // T-ZST-66 to 73: combine.
            cases.Add(P("T-ZST-66", "ZUNION", @"
ZADD {p}a 1 x 2 y
ZADD {p}b 3 y 4 z
ZUNION 2 {p}a {p}b
ZUNION 2 {p}a {p}b WITHSCORES
ZUNION 3 {p}a {p}missing {p}b WITHSCORES
ZUNION 1 {p}missing
"));
            cases.Add(P("T-ZST-67", "ZINTER", @"
ZADD {p}a 1 x 2 y 3 w
ZADD {p}b 3 y 4 z 1 w
ZINTER 2 {p}a {p}b
ZINTER 2 {p}a {p}b WITHSCORES
ZINTER 2 {p}a {p}missing
"));
            cases.Add(P("T-ZST-68", "ZDIFF", @"
ZADD {p}a 1 x 2 y 3 w
ZADD {p}b 3 y
ZDIFF 2 {p}a {p}b
ZDIFF 2 {p}a {p}b WITHSCORES
ZDIFF 1 {p}a
ZDIFF 2 {p}missing {p}a
ZDIFF 2 {p}a {p}missing WITHSCORES
"));
            cases.Add(P("T-ZST-69", "WEIGHTS", @"
ZADD {p}a 1 x 2 y
ZADD {p}b 3 y 4 z
ZUNION 2 {p}a {p}b WEIGHTS 2 3 WITHSCORES
ZINTER 2 {p}a {p}b WEIGHTS 0.5 -1 WITHSCORES
ZUNION 2 {p}a {p}b WEIGHTS inf 1 WITHSCORES
ZUNION 2 {p}a {p}b WEIGHTS 0 0 WITHSCORES
ZUNION 2 {p}a {p}b WEIGHTS 1
ZUNION 2 {p}a {p}b WEIGHTS 1 x
"));
            cases.Add(P("T-ZST-70", "AGGREGATE SUM, MIN, and MAX", @"
ZADD {p}a 1 x 5 y
ZADD {p}b 3 x 4 y
ZUNION 2 {p}a {p}b AGGREGATE MIN WITHSCORES
ZUNION 2 {p}a {p}b AGGREGATE MAX WITHSCORES
ZINTER 2 {p}a {p}b AGGREGATE SUM WITHSCORES
ZINTER 2 {p}a {p}b WEIGHTS 2 1 AGGREGATE max WITHSCORES
ZUNION 2 {p}a {p}b AGGREGATE AVG
ZADD {p}c inf x
ZADD {p}d -inf x
ZUNION 2 {p}c {p}d WITHSCORES
ZUNION 2 {p}c {p}d AGGREGATE MAX WITHSCORES
"));
            cases.Add(P("T-ZST-71", "Plain sets as inputs score 1", @"
SADD {p}s x y q
ZADD {p}z 5 x 6 w
ZUNION 2 {p}s {p}z WITHSCORES
ZINTER 2 {p}s {p}z WITHSCORES
ZDIFF 2 {p}z {p}s WITHSCORES
ZUNION 2 {p}s {p}z WEIGHTS 10 1 WITHSCORES
ZINTERSTORE {p}d 2 {p}s {p}z
ZRANGE {p}d 0 -1 WITHSCORES
ZINTERCARD 2 {p}s {p}z
"));
            cases.Add(P("T-ZST-72", "Combine results order by score then member", @"
ZADD {p}a 1 c 1 b 2 a
ZADD {p}b 1 a 0 d
ZUNION 2 {p}a {p}b WITHSCORES
ZINTER 2 {p}a {p}b WITHSCORES
ZDIFF 2 {p}a {p}b
"));
            cases.Add(P("T-ZST-73", "Combine argument errors", @"
ZADD {p}a 1 x
ZUNION 0 {p}a
ZUNION 2 {p}a
ZUNION -1 {p}a
ZUNION 1 {p}a WEIGHTS
ZUNION 1 {p}a AGGREGATE
ZUNION 1 {p}a FOO
ZDIFF 1 {p}a WEIGHTS 1
ZDIFF 1 {p}a AGGREGATE MIN
ZINTER x {p}a
SET {p}s x
ZUNION 2 {p}a {p}s
ZINTER 2 {p}a {p}s
ZDIFF 2 {p}a {p}s
"));

            // T-ZST-74 to 76: store variants.
            cases.Add(P("T-ZST-74", "ZUNIONSTORE", @"
ZADD {p}a 1 x 2 y
ZADD {p}b 3 y
SET {p}d str
ZUNIONSTORE {p}d 2 {p}a {p}b WEIGHTS 1 2
ZRANGE {p}d 0 -1 WITHSCORES
ZUNIONSTORE {p}d 1 {p}missing
EXISTS {p}d
ZUNIONSTORE {p}a 2 {p}a {p}b AGGREGATE MAX
ZRANGE {p}a 0 -1 WITHSCORES
ZUNIONSTORE {p}d 1 {p}a WITHSCORES
"));
            cases.Add(P("T-ZST-75", "ZINTERSTORE", @"
ZADD {p}a 1 x 2 y
ZADD {p}b 3 y 4 z
HSET {p}d f v
ZINTERSTORE {p}d 2 {p}a {p}b
TYPE {p}d
ZRANGE {p}d 0 -1 WITHSCORES
ZINTERSTORE {p}d 2 {p}a {p}missing
EXISTS {p}d
"));
            cases.Add(P("T-ZST-76", "ZDIFFSTORE", @"
ZADD {p}a 1 x 2 y 3 z
ZADD {p}b 3 y
ZDIFFSTORE {p}d 2 {p}a {p}b
ZRANGE {p}d 0 -1 WITHSCORES
ZDIFFSTORE {p}d 2 {p}a {p}a
EXISTS {p}d
ZDIFFSTORE {p}d 1 {p}a WEIGHTS 1
"));
            cases.Add(P("T-ZST-77", "ZINTERCARD", @"
ZADD {p}a 1 x 2 y 3 z
ZADD {p}b 1 y 2 z 3 w
ZINTERCARD 2 {p}a {p}b
ZINTERCARD 2 {p}a {p}b LIMIT 1
ZINTERCARD 2 {p}a {p}b LIMIT 0
ZINTERCARD 2 {p}a {p}missing
ZINTERCARD 0 {p}a
ZINTERCARD 3 {p}a {p}b
ZINTERCARD 2 {p}a {p}b LIMIT -1
ZINTERCARD 2 {p}a {p}b FOO
"));
            cases.Add(P("T-ZST-78", "ZSCAN", @"
ZADD {p}z 1 a 2 b 3 c 1.5 foo
ZSCAN {p}z 0
ZSCAN {p}z 0 MATCH f*
ZSCAN {p}z 0 COUNT 100 MATCH *
ZSCAN {p}z 0 NOSCORES
ZSCAN {p}missing 0
ZSCAN {p}z x
ZSCAN {p}z 0 COUNT 0
ZSCAN {p}z 0 NOVALUES
"));
            cases.Add(P("T-ZST-79", "Score formatting in RESP2 and RESP3", @"
ZADD {p}z 0.1 a 1e-7 b 123456789012345678 c -0.0 d 3.0 e 1.5e+300 f 0.30000000000000004 g 5e-324 h
ZRANGE {p}z 0 -1 WITHSCORES
ZSCORE {p}z a
ZSCORE {p}z b
ZSCORE {p}z c
ZSCORE {p}z d
ZSCORE {p}z h
ZMSCORE {p}z f g
ZINCRBY {p}z 0.2 a
ZRANK {p}z c WITHSCORE
ZPOPMAX {p}z
ZADD {p}one 5e-324 h
ZRANDMEMBER {p}one -1 WITHSCORES
ZRANDMEMBER {p}one 1 WITHSCORES
"));

            cases.Add(P("T-ZST-WRONGTYPE", "Every sorted-set command against a key of another type", WrongTypeScript()));

            cases.Add(target == TestTargetEnum.Memory ? SkipListInvariants() : SetFamilyCaseKit.Skip(SuiteId, "T-ZST-80", "Skip list invariants after 1,000,000 random operations", "Memory only (the Memory engine's skip list)"));
            cases.Add(target == TestTargetEnum.Durable ? DurableRanks() : SetFamilyCaseKit.Skip(SuiteId, "T-ZST-81", "Rank queries are correct at 100,000 members", "Durable only (PostgreSQL rank queries)"));
            cases.Add(ConcurrentIncrements());
            cases.Add(Leaderboard());
            cases.Add(Events());

            // T-ZST-85 to 90: parity script blocks and a fuzz seed set.
            cases.Add(P("T-ZST-85", "Block: leaderboard", @"
ZADD {p}lb 100 alice 85 bob 92 carol 85 dave 70 erin
ZINCRBY {p}lb 10 bob
ZREVRANGE {p}lb 0 2 WITHSCORES
ZREVRANK {p}lb carol
ZRANK {p}lb dave WITHSCORE
ZCOUNT {p}lb 90 +inf
ZRANGE {p}lb +inf 90 BYSCORE REV LIMIT 0 2 WITHSCORES
ZREM {p}lb erin
ZPOPMAX {p}lb
ZCARD {p}lb
ZRANGE {p}lb 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-86", "Block: lexicographic autocomplete", @"
ZADD {p}ac 0 apple 0 apricot 0 banana 0 band 0 bandana 0 can
ZRANGEBYLEX {p}ac [ban (bao
ZRANGEBYLEX {p}ac [ap (aq LIMIT 0 1
ZLEXCOUNT {p}ac [b (c
ZREVRANGEBYLEX {p}ac (c [b
ZREMRANGEBYLEX {p}ac [ban (bao
ZRANGE {p}ac 0 -1
ZRANGESTORE {p}out {p}ac - + BYLEX LIMIT 1 2
ZRANGE {p}out 0 -1 WITHSCORES
"));
            cases.Add(P("T-ZST-87", "Block: time window", @"
ZADD {p}tw 1700000000 e1 1700000060 e2 1700000120 e3 1700000180 e4
ZRANGEBYSCORE {p}tw 1700000060 1700000120
ZREMRANGEBYSCORE {p}tw -inf (1700000120
ZRANGE {p}tw 0 -1 WITHSCORES
ZADD {p}tw GT 1700000300 e3
ZADD {p}tw LT 1700000000 e4
ZRANGE {p}tw 0 -1 WITHSCORES
ZMSCORE {p}tw e1 e3 e4
"));
            cases.Add(P("T-ZST-88", "Block: combining scoreboards", @"
ZADD {p}w1 10 a 20 b 30 c
ZADD {p}w2 5 b 15 c 25 d
SADD {p}vip a d
ZUNIONSTORE {p}tot 2 {p}w1 {p}w2
ZRANGE {p}tot 0 -1 WITHSCORES
ZINTERSTORE {p}both 2 {p}w1 {p}w2 AGGREGATE MIN
ZRANGE {p}both 0 -1 WITHSCORES
ZDIFFSTORE {p}only 2 {p}w1 {p}w2
ZRANGE {p}only 0 -1 WITHSCORES
ZINTER 2 {p}tot {p}vip WITHSCORES
ZUNION 3 {p}w1 {p}w2 {p}vip WEIGHTS 1 1 100 WITHSCORES
ZINTERCARD 2 {p}tot {p}vip
"));
            cases.Add(P("T-ZST-89", "Block: ZMOVE", @"
ZADD {p}src 1 a 2 b 3 c 4 d
ZMOVE {p}src {p}dst MIN
ZMOVE {p}src {p}dst MAX COUNT 2
ZRANGE {p}src 0 -1 WITHSCORES
ZRANGE {p}dst 0 -1 WITHSCORES
ZMOVE {p}src {p}dst BYSCORE 0 10
EXISTS {p}src
ZMOVE {p}missing {p}dst MIN
ZMOVE {p}dst {p}dst MIN
ZRANGE {p}dst 0 -1 WITHSCORES
ZADD {p}m 1 x 2 y 3 q
ZMOVEMEMBER {p}m {p}n MEMBERS 2 x nothere
ZMOVEMEMBER {p}m {p}m MEMBERS 1 y
ZADD {p}n 9 y
ZMOVEMEMBER {p}m {p}n NX MEMBERS 2 y q
ZMOVEMEMBER {p}m {p}n XX MEMBERS 1 y
ZRANGE {p}n 0 -1 WITHSCORES
EXISTS {p}m
"));
            cases.Add(RespFamilyCases.Resp(SuiteId, "T-ZST-96", "BZMOVE from a key to itself moves nothing and does not wait", async (px, prefix, ct) =>
            {
                await px.CommandAsync("ZADD", prefix + "z", "1", "a", "2", "b");
                foreach (string key in new string[] { "missing", "z" })
                {
                    Stopwatch watch = Stopwatch.StartNew();
                    string reply = await px.CommandAsync("BZMOVE", prefix + key, prefix + key, "MIN", "20");
                    Check.Equal("*-1\r\n", reply, key);
                    Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), key + " answers at once, took " + watch.ElapsedMilliseconds + " ms");
                }
                Check.Equal(":2\r\n", await px.CommandAsync("ZCARD", prefix + "z"), "nothing moved");
            }));
            cases.Add(P("T-ZST-90", "Block: fuzz seed set", FuzzScript()));

            cases.Add(EnvelopeRoundTrip());
            cases.Add(EnvelopeExtremes());
            cases.Add(EnvelopeRefusals());
            cases.Add(RestCommandCase("T-ZST-94", "Score edge values through the REST command endpoint", async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { "inf", "top", "-inf", "bottom", "1.5", "mid", "-0", "zero", "1e308", "huge" }, ct);
                Check.Equal("inf", ScoreText(await DataTypeApi.ReplyAsync(c, "z", "ZSCORE", new object?[] { "top" }, ct)), "+inf as the string inf");
                Check.Equal("-inf", ScoreText(await DataTypeApi.ReplyAsync(c, "z", "ZSCORE", new object?[] { "bottom" }, ct)), "-inf as the string -inf");
                Check.Equal(1.5, Double.Parse(ScoreText(await DataTypeApi.ReplyAsync(c, "z", "ZSCORE", new object?[] { "mid" }, ct)), CultureInfo.InvariantCulture), "1.5");
                Check.Equal(0.0, Double.Parse(ScoreText(await DataTypeApi.ReplyAsync(c, "z", "ZSCORE", new object?[] { "zero" }, ct)), CultureInfo.InvariantCulture), "-0 stored as 0");
                Check.Equal(1e308, Double.Parse(ScoreText(await DataTypeApi.ReplyAsync(c, "z", "ZSCORE", new object?[] { "huge" }, ct)), CultureInfo.InvariantCulture), "1e308 kept");
                JsonElement order = await DataTypeApi.ReplyAsync(c, "z", "ZRANGE", new object?[] { 0, -1 }, ct);
                Check.Equal("[\"bottom\",\"zero\",\"mid\",\"huge\",\"top\"]", order.GetRawText(), "ordered by score");
                Check.Equal(3L, (await DataTypeApi.ReplyAsync(c, "z", "ZCOUNT", new object?[] { "(1", "+inf" }, ct)).GetInt64(), "exclusive and infinite bounds");
            }));
            cases.Add(RestCommandCase("T-ZST-95", "Score errors through the REST command endpoint", async (c, ct) =>
            {
                JsonElement nan = await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { "nan", "m" }, 400, ct);
                Check.Equal("CommandError", DataTypeApi.ErrorOf(nan), "error code");
                Check.Equal("ERR value is not a valid float", DataTypeApi.MessageOf(nan), "Redis text for nan");
                JsonElement text = await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { "abc", "m" }, 400, ct);
                Check.Equal("ERR value is not a valid float", DataTypeApi.MessageOf(text), "Redis text for a word");
                await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { "inf", "m" }, ct);
                JsonElement sum = await DataTypeApi.CommandAsync(c, "z", "ZINCRBY", new object?[] { "-inf", "m" }, 400, ct);
                Check.Equal("ERR resulting score is not a number (NaN)", DataTypeApi.MessageOf(sum), "inf plus -inf");
                Check.Equal("inf", ScoreText(await DataTypeApi.ReplyAsync(c, "z", "ZSCORE", new object?[] { "m" }, ct)), "unchanged after the refusal");
            }));

            return new TestSuiteDescriptor(SuiteId, "RESP sorted sets (T-ZST)", cases);
        }

        private static TestCaseDescriptor RestCommandCase(string id, string name, Func<string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                string container = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
                try
                {
                    await body(container, ct).ConfigureAwait(false);
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(container, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static string ScoreText(JsonElement reply)
        {
            return reply.ValueKind == JsonValueKind.String ? reply.GetString() ?? String.Empty : reply.GetRawText();
        }

        #region Private-Methods

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RedisParityRunner.Case(SuiteId, id, id + ": " + name, script);
        }

        private static string RankScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("ZADD {p}z");
            for (int i = 0; i < 200; i++) sb.Append(' ').Append((i % 37).ToString(CultureInfo.InvariantCulture)).Append(" m").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            foreach (int i in new int[] { 0, 1, 36, 37, 99, 150, 199 })
            {
                sb.AppendLine("ZRANK {p}z m" + i.ToString(CultureInfo.InvariantCulture) + " WITHSCORE");
                sb.AppendLine("ZREVRANK {p}z m" + i.ToString(CultureInfo.InvariantCulture));
            }
            sb.AppendLine("ZRANGE {p}z 100 105 WITHSCORES");
            sb.AppendLine("ZRANGE {p}z 5 6 BYSCORE LIMIT 3 4");
            sb.AppendLine("OBJECT ENCODING {p}z");
            return sb.ToString();
        }

        private static string FuzzScript()
        {
            // A fixed seed, so the script is the same on every run; commands mix every family member.
            Random random = new Random(20261206);
            string[] members = new string[] { "a", "b", "c", "d", "e", "f", "g", "h" };
            string[] scores = new string[] { "0", "1", "-1", "2.5", "1e3", "-inf", "inf", "0.1", "7" };
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 120; i++)
            {
                string m = members[random.Next(members.Length)];
                string s = scores[random.Next(scores.Length)];
                string key = random.Next(3) == 0 ? "{p}y" : "{p}x";
                switch (random.Next(14))
                {
                    case 0: sb.AppendLine("ZADD " + key + " " + s + " " + m); break;
                    case 1: sb.AppendLine("ZADD " + key + " GT CH " + s + " " + m); break;
                    case 2: sb.AppendLine("ZINCRBY " + key + " " + s + " " + m); break;
                    case 3: sb.AppendLine("ZREM " + key + " " + m); break;
                    case 4: sb.AppendLine("ZRANGE " + key + " 0 -1 WITHSCORES"); break;
                    case 5: sb.AppendLine("ZRANK " + key + " " + m + " WITHSCORE"); break;
                    case 6: sb.AppendLine("ZCOUNT " + key + " (0 +inf"); break;
                    case 7: sb.AppendLine("ZPOPMIN " + key); break;
                    case 8: sb.AppendLine("ZRANGEBYSCORE " + key + " -inf " + s + " WITHSCORES LIMIT 0 3"); break;
                    case 9: sb.AppendLine("ZUNIONSTORE {p}u 2 {p}x {p}y AGGREGATE MAX"); break;
                    case 10: sb.AppendLine("ZRANGE {p}u 0 -1 WITHSCORES"); break;
                    case 11: sb.AppendLine("ZADD " + key + " LT " + s + " " + m); break;
                    case 12: sb.AppendLine("ZREMRANGEBYRANK " + key + " 0 0"); break;
                    default: sb.AppendLine("ZMSCORE " + key + " " + m + " a"); break;
                }
            }
            sb.AppendLine("ZRANGE {p}x 0 -1 WITHSCORES");
            sb.AppendLine("ZRANGE {p}y 0 -1 WITHSCORES");
            return sb.ToString();
        }

        private static string WrongTypeScript()
        {
            return @"
SET {p}str v
ZADD {p}z 1 a
ZADD {p}str 1 a
ZINCRBY {p}str 1 a
ZREM {p}str a
ZCARD {p}str
ZSCORE {p}str a
ZMSCORE {p}str a
ZRANK {p}str a
ZREVRANK {p}str a WITHSCORE
ZCOUNT {p}str 0 1
ZLEXCOUNT {p}str - +
ZRANGE {p}str 0 -1
ZRANGE {p}str 0 1 BYSCORE
ZRANGESTORE {p}d {p}str 0 -1
ZRANGESTORE {p}z {p}str 0 -1
ZREVRANGE {p}str 0 -1
ZRANGEBYSCORE {p}str 0 1
ZREVRANGEBYSCORE {p}str 1 0
ZRANGEBYLEX {p}str - +
ZREVRANGEBYLEX {p}str + -
ZREMRANGEBYRANK {p}str 0 1
ZREMRANGEBYSCORE {p}str 0 1
ZREMRANGEBYLEX {p}str - +
ZPOPMIN {p}str
ZPOPMAX {p}str 2
ZMPOP 1 {p}str MIN
ZMPOP 2 {p}missing {p}str MAX
ZRANDMEMBER {p}str
ZRANDMEMBER {p}str 2 WITHSCORES
ZUNION 2 {p}z {p}str
ZINTER 2 {p}z {p}str
ZDIFF 2 {p}z {p}str
ZDIFF 2 {p}str {p}z
ZUNIONSTORE {p}d 2 {p}z {p}str
ZINTERSTORE {p}d 2 {p}z {p}str
ZDIFFSTORE {p}d 2 {p}str {p}z
ZINTERCARD 2 {p}z {p}str
ZSCAN {p}str 0
ZMOVE {p}str {p}z MIN
ZMOVE {p}z {p}str MIN
EXISTS {p}d
GET {p}str
LPUSH {p}l x
ZADD {p}l 1 a
ZRANGE {p}l 0 -1
HSET {p}h f v
ZSCORE {p}h f
ZRANGE {p}z 0 -1 WITHSCORES
";
        }

        private static TestCaseDescriptor SkipListInvariants()
        {
            return new TestCaseDescriptor(SuiteId, "T-ZST-80", "T-ZST-80: Skip list invariants after 1,000,000 random operations (Memory; about 2 seconds)", ct =>
            {
                Random random = new Random(80);
                SkipList list = new SkipList();
                Dictionary<string, double> model = new Dictionary<string, double>(StringComparer.Ordinal);
                List<string> names = new List<string>();
                for (int i = 0; i < 5000; i++) names.Add("m" + i.ToString(CultureInfo.InvariantCulture));
                for (int op = 0; op < 1000000; op++)
                {
                    string name = names[random.Next(names.Count)];
                    ByteKey key = new ByteKey(Encoding.ASCII.GetBytes(name));
                    double score = random.Next(4) == 0 ? random.Next(10) : Math.Round(random.NextDouble() * 1000, 2);
                    double current;
                    bool present = model.TryGetValue(name, out current);
                    int kind = random.Next(3);
                    if (kind == 0 && !present)
                    {
                        list.Insert(score, key);
                        model[name] = score;
                    }
                    else if (kind == 1 && present)
                    {
                        list.UpdateScore(current, key, score);
                        model[name] = score;
                    }
                    else if (kind == 2 && present)
                    {
                        Check.True(list.Delete(current, key), "delete finds the member");
                        model.Remove(name);
                    }
                    else if (present)
                    {
                        long rank = list.GetRank(current, key);
                        Check.True(rank >= 1, "a present member has a rank");
                        SkipListEntry entry;
                        Check.True(list.TryGetByRank(rank, out entry), "rank lookup");
                        Check.Equal(name, Encoding.ASCII.GetString(entry.Member.Bytes), "rank round trip");
                    }
                }

                Check.Equal((long)model.Count, list.Count, "count matches the model");
                List<SkipListEntry> all = new List<SkipListEntry>();
                list.CopyRange(1, list.Count, false, all);
                Check.Equal(model.Count, all.Count, "every member listed");
                for (int i = 0; i < all.Count; i++)
                {
                    string name = Encoding.ASCII.GetString(all[i].Member.Bytes);
                    Check.Equal(model[name], all[i].Score, "score of " + name);
                    if (i > 0)
                    {
                        int order = all[i - 1].Score.CompareTo(all[i].Score);
                        if (order == 0) order = all[i - 1].Member.CompareTo(all[i].Member);
                        Check.True(order < 0, "strict score-then-member order at " + i.ToString(CultureInfo.InvariantCulture));
                    }
                    if (i % 97 == 0) Check.Equal((long)i + 1, list.GetRank(all[i].Score, all[i].Member), "rank of position " + i.ToString(CultureInfo.InvariantCulture));
                }
                List<SkipListEntry> reverse = new List<SkipListEntry>();
                list.CopyRange(1, list.Count, true, reverse);
                for (int i = 0; i < reverse.Count; i++) Check.True(reverse[i].Member.Equals(all[all.Count - 1 - i].Member), "reverse order");
                long first = list.FirstRankInScoreRange(100, false, 200, true);
                long last = list.LastRankInScoreRange(100, false, 200, true);
                int expected = 0;
                foreach (double s in model.Values) if (s >= 100 && s < 200) expected++;
                long counted = first < 1 || last < first ? 0 : last - first + 1;
                Check.Equal((long)expected, counted, "score range [100, 200) size");
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor DurableRanks()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-ZST-81", "Rank queries are correct at 100,000 members (Durable; seeded through the envelope, about 5 seconds)", async (engine, context, sub, ct) =>
            {
                SortedSetEnvelope seed = new SortedSetEnvelope();
                for (int i = 0; i < 100000; i++) seed.Entries.Add(new SortedSetEntry(Encoding.ASCII.GetBytes("m" + i.ToString(CultureInfo.InvariantCulture)), (i * 7919L) % 100000));
                await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "big", Envelope = seed }, ct);
                Check.Equal(":100000\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZCARD", "big"), "count");
                Random random = new Random(81);
                for (int probe = 0; probe < 50; probe++)
                {
                    int i = random.Next(100000);
                    string member = "m" + i.ToString(CultureInfo.InvariantCulture);
                    long score = (i * 7919L) % 100000;
                    Check.Equal(score, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANK", "big", member)), "rank of " + member);
                    Check.Equal(99999 - score, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZREVRANK", "big", member)), "reverse rank of " + member);
                    string at = await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANGE", "big", score.ToString(CultureInfo.InvariantCulture), score.ToString(CultureInfo.InvariantCulture));
                    Check.Equal(member, SetFamilyCaseKit.Bulks(at)[0], "member at rank " + score.ToString(CultureInfo.InvariantCulture));
                }
                List<string> tail = SetFamilyCaseKit.Bulks(await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANGE", "big", "-3", "-1"));
                Check.Equal("m" + Inverse(99999).ToString(CultureInfo.InvariantCulture), tail[2], "highest member");
                Check.Equal(10L, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZREMRANGEBYRANK", "big", "50000", "50009")), "remove ten in the middle");
                Check.Equal(50000L, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANK", "big", "m" + Inverse(50010).ToString(CultureInfo.InvariantCulture))), "ranks close up after a removal");
                Check.Equal(25000L, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZCOUNT", "big", "(74999", "+inf")), "count by score");
                Check.Equal(":1\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZADD", "big", "-1", "first"), "a new member");
                Check.Equal(0L, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANK", "big", "first")), "the new lowest member ranks first");
                Check.Equal(99990L, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZREVRANK", "big", "first")), "and last in reverse");
            });
        }

        private static int Inverse(int score)
        {
            // The member whose score is the given value: i * 7919 mod 100000 == score.
            for (int i = 0; i < 100000; i++)
            {
                if ((i * 7919L) % 100000 == score) return i;
            }
            return -1;
        }

        private static TestCaseDescriptor ConcurrentIncrements()
        {
            return SetFamilyCaseKit.WorkersCase(SuiteId, "T-ZST-82", "200 concurrent workers ZINCRBY one member (two nodes on Durable)", 200, async (pool, ct) =>
            {
                await SetFamilyCaseKit.Parallel(200, async i =>
                {
                    for (int j = 0; j < 5; j++)
                    {
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "ZINCRBY", "@z", "1", "hot"));
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "ZINCRBY", "@z", "0.5", "w" + (i % 10).ToString(CultureInfo.InvariantCulture)));
                    }
                });
                Check.Equal(",1000\r\n", await pool.Run(0, ct, "ZSCORE", "@z", "hot"), "every increment landed");
                Check.Equal(",50\r\n", await pool.Run(1, ct, "ZSCORE", "@z", "w3"), "per-member increments");
                Check.Equal(11L, SetFamilyCaseKit.Int(await pool.Run(0, ct, "ZCARD", "@z")), "members");
            });
        }

        private static TestCaseDescriptor Leaderboard()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-ZST-83", "Leaderboard top 10 of 100,000 members within budget (seeded through the envelope; 100 queries under 5 seconds)", async (engine, context, sub, ct) =>
            {
                SortedSetEnvelope seed = new SortedSetEnvelope();
                for (int i = 0; i < 100000; i++) seed.Entries.Add(new SortedSetEntry(Encoding.ASCII.GetBytes("player" + i.ToString(CultureInfo.InvariantCulture)), i));
                await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "lb", Envelope = seed }, ct);
                Stopwatch watch = Stopwatch.StartNew();
                for (int q = 0; q < 100; q++)
                {
                    List<string> top = SetFamilyCaseKit.Bulks(await SetFamilyCaseKit.Exec(engine, context, ct, "ZREVRANGE", "lb", "0", "9", "WITHSCORES"));
                    Check.Equal(10, top.Count, "ten members");
                    Check.Equal("player99999", top[0], "the leader");
                    Check.Equal("player99990", top[9], "tenth place");
                }
                watch.Stop();
                Check.True(watch.ElapsedMilliseconds < 5000, "100 top-10 queries took " + watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
                SetFamilyCaseKit.Ok(await SetFamilyCaseKit.Exec(engine, context, ct, "ZINCRBY", "lb", "1000000", "player5"));
                Check.Equal("player5", SetFamilyCaseKit.Bulks(await SetFamilyCaseKit.Exec(engine, context, ct, "ZREVRANGE", "lb", "0", "0"))[0], "a new leader");
                Check.Equal(0L, SetFamilyCaseKit.Int(await SetFamilyCaseKit.Exec(engine, context, ct, "ZREVRANK", "lb", "player5")), "the new leader's rank");
            });
        }

        private static TestCaseDescriptor Events()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-ZST-84", "Sorted-set writes publish Modified with the Redis event name; emptying deletes", async (engine, context, sub, ct) =>
            {
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zadd", ValueTypeEnum.SortedSet, false, "ZADD", "z", "1", "a", "2", "b", "3", "c");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zadd", ValueTypeEnum.SortedSet, true, "ZADD", "z", "5", "d");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zincr", ValueTypeEnum.SortedSet, true, "ZINCRBY", "z", "1", "a");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zrem", ValueTypeEnum.SortedSet, true, "ZREM", "z", "d");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zpopmin", ValueTypeEnum.SortedSet, true, "ZPOPMIN", "z");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zpopmax", ValueTypeEnum.SortedSet, true, "ZPOPMAX", "z");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zadd", ValueTypeEnum.SortedSet, true, "ZADD", "z", "7", "e", "8", "f", "9", "g");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zremrangebyscore", ValueTypeEnum.SortedSet, true, "ZREMRANGEBYSCORE", "z", "9", "9");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zremrangebyrank", ValueTypeEnum.SortedSet, true, "ZREMRANGEBYRANK", "z", "0", "0");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zunionstore", ValueTypeEnum.SortedSet, false, "ZUNIONSTORE", "u", "1", "z");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zinterstore", ValueTypeEnum.SortedSet, false, "ZINTERSTORE", "i", "2", "z", "u");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zdiffstore", ValueTypeEnum.SortedSet, false, "ZDIFFSTORE", "d", "1", "z");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zrangestore", ValueTypeEnum.SortedSet, false, "ZRANGESTORE", "r", "z", "0", "-1");
                Check.Equal(":0\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZADD", "z", "XX", "100", "nothere"), "a no-op ZADD");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "zremrangebylex", ValueTypeEnum.SortedSet, true, "ZREMRANGEBYLEX", "z", "-", "+");
                PepperX.Core.Events.ObjectEvent? deleted = await SetFamilyCaseKit.NextMatchingAsync(sub, ObjectEventTypeEnum.Deleted, null);
                Check.NotNull(deleted, "emptying the sorted set deletes it");
                Check.Equal("z", deleted!.Key, "deleted key");
            });
        }

        private static TestCaseDescriptor EnvelopeRoundTrip()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-ZST-91", "Edge scores round trip through the envelope (read, replace into a new key, read over the command path)", async (engine, context, sub, ct) =>
            {
                SetFamilyCaseKit.Ok(await SetFamilyCaseKit.Exec(engine, context, ct, "ZADD", "z", "-inf", "a", "inf", "b", "5e-324", "c", "1.7976931348623157e308", "d", "-0", "e", "0.1", "f", "123456789012345678", "g"));
                ValueReadResult read = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "z" }, ct);
                Check.NotNull(read.Envelope, "an envelope");
                byte[] json = ValueEnvelopeWriter.Write(read.Envelope!);
                ValueEnvelope back = ValueEnvelopeReader.Read(json, 1024 * 1024);
                await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "copy", Envelope = back }, ct);
                string expected = await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANGE", "z", "0", "-1", "WITHSCORES");
                Check.Equal(expected, await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANGE", "copy", "0", "-1", "WITHSCORES"), "same members and scores after the round trip");
                Check.Equal(",-inf\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZSCORE", "copy", "a"), "-inf kept");
                Check.Equal(",inf\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZSCORE", "copy", "b"), "inf kept");
                foreach (string member in new string[] { "c", "d", "e", "f", "g" })
                {
                    Check.Equal(await SetFamilyCaseKit.Exec(engine, context, ct, "ZSCORE", "z", member), await SetFamilyCaseKit.Exec(engine, context, ct, "ZSCORE", "copy", member), "score of " + member + " kept exactly");
                }
            });
        }

        private static TestCaseDescriptor EnvelopeExtremes()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-ZST-92", "An envelope written with string infinities and exponents reads back over the command path", async (engine, context, sub, ct) =>
            {
                string text = "{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"lo\",\"Score\":\"-inf\"},{\"Member\":\"hi\",\"Score\":\"inf\"},{\"Member\":\"x\",\"Score\":1e-7},{\"Member\":\"y\",\"Score\":-2.5},{\"Member\":\"z\",\"Score\":1e300}]}";
                ValueEnvelope envelope = ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(text), 1024 * 1024);
                await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "z", Envelope = envelope }, ct);
                SetFamilyCaseKit.Ok(await SetFamilyCaseKit.Exec(engine, context, ct, "ZADD", "ref", "-inf", "lo", "inf", "hi", "1e-7", "x", "-2.5", "y", "1e300", "z"));
                Check.Equal(await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANGE", "ref", "0", "-1", "WITHSCORES"), await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANGE", "z", "0", "-1", "WITHSCORES"), "the same order and scores as ZADD gives");
                Check.Equal(":1\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZCOUNT", "z", "-inf", "-inf"), "the -inf member counts at -inf");
                Check.Equal(":4\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZRANK", "z", "hi"), "inf ranks last");
            });
        }

        private static TestCaseDescriptor EnvelopeRefusals()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-ZST-93", "Envelopes with a nan or non-numeric score are refused and leave the key alone", async (engine, context, sub, ct) =>
            {
                SetFamilyCaseKit.Ok(await SetFamilyCaseKit.Exec(engine, context, ct, "ZADD", "z", "1", "keep"));
                foreach (string bad in new string[] { "\"nan\"", "\"ten\"", "null", "\"\"" })
                {
                    string text = "{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"m\",\"Score\":" + bad + "}]}";
                    bool refused = false;
                    try
                    {
                        ValueEnvelope envelope = ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(text), 1024 * 1024);
                        await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "z", Envelope = envelope }, ct);
                    }
                    catch (Exception e) when (!(e is OperationCanceledException))
                    {
                        refused = true;
                    }
                    Check.True(refused, "score " + bad + " refused");
                    Check.Equal(",1\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "ZSCORE", "z", "keep"), "the key is unchanged after " + bad);
                }
            });
        }

        #endregion
    }
}
