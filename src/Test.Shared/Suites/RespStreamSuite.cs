namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-XST: stream entries over RESP (per target). Deterministic replies are parity scripts against the pinned
    /// Redis in RESP2 and RESP3; ids generated from the clock are compared by type and length. Engine-level cases
    /// cover the envelope round trip, concurrent ids, the size budget, and events (<see cref="RespStreamEngineCases"/>).
    /// </summary>
    public static class RespStreamSuite
    {
        #region Private-Members

        private const string SuiteId = "RespStream";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // XADD (7).
            cases.Add(Parity("T-XST-01", "XADD with * generates increasing ids", @"
@type XADD {p}x * f v
@type XADD {p}x * f v2
XLEN {p}x
@len XRANGE {p}x - +
@type XADD {p}x 1-* f v
XADD {p}y * f
XADD {p}y *
XADD {p}y * a 1 b
"));
            cases.Add(Parity("T-XST-02", "XADD with explicit ids", @"
XADD {p}x 1-1 f v
XADD {p}x 1-2 f v
XADD {p}x 5 f v
XADD {p}x 18446744073709551615-0 f v
XRANGE {p}x - +
XADD {p}y 0-1 a 1 b 2 c 3
XADD {p}y 1-0 a 1 a 2
XRANGE {p}y - +
XADD {p}z 01-01 f v
XADD {p}z ' 2-1' f v
XADD {p}z 3-x f v
XADD {p}z -1 f v
XADD {p}z 1--1 f v
XADD {p}z 18446744073709551616-0 f v
XRANGE {p}z - +
"));
            cases.Add(Parity("T-XST-03", "XADD with ms-* sequences", @"
XADD {p}x 10-* f v
XADD {p}x 10-* f v
XADD {p}x 10-* f v
XADD {p}x 11-* f v
XADD {p}x 0-* f v
XADD {p}x 9-* f v
XADD {p}y 0-* f v
XADD {p}z 18446744073709551615-18446744073709551615 f v
XADD {p}z 18446744073709551615-* f v
XADD {p}z * f v
XRANGE {p}x - +
"));
            cases.Add(Parity("T-XST-04", "XADD at or below the last id is refused with Redis's text", @"
XADD {p}x 5-5 f v
XADD {p}x 5-5 f v
XADD {p}x 5-4 f v
XADD {p}x 4-9 f v
XADD {p}x 5-6 f v
XDEL {p}x 5-6
XADD {p}x 5-6 f v
XLEN {p}x
"));
            cases.Add(Parity("T-XST-05", "XADD with 0-0 is refused", @"
XADD {p}x 0-0 f v
EXISTS {p}x
XADD {p}x 0 f v
XADD {p}x 0-1 f v
XADD {p}x 0-0 f v
XRANGE {p}x - +
"));
            cases.Add(Parity("T-XST-06", "XADD NOMKSTREAM", @"
XADD {p}x NOMKSTREAM 1-1 f v
EXISTS {p}x
XADD {p}x 1-1 f v
XADD {p}x NOMKSTREAM 2-1 f v
XADD {p}x NOMKSTREAM MAXLEN 1 3-1 f v
XRANGE {p}x - +
"));
            cases.Add(Parity("T-XST-07", "XADD argument errors", @"
XADD {p}x
XADD {p}x 1-1
XADD {p}x 1-1 f
XADD {p}x 1-1 f v g
XADD {p}x MAXLEN
XADD {p}x MAXLEN -1 1-1 f v
XADD {p}x MAXLEN x 1-1 f v
XADD {p}x MINID 1-1 MAXLEN 1 2-1 f v
XADD {p}x MAXLEN = 1 LIMIT 10 1-1 f v
XADD {p}x MAXLEN ~ 1 LIMIT -1 1-1 f v
XADD {p}x NOMKSTREAM NOMKSTREAM 1-1 f v
XADD {p}x FOO 1-1 f v
EXISTS {p}x
"));

            // Trimming on XADD (6).
            cases.Add(Parity("T-XST-08", "XADD MAXLEN trims exactly", @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XADD {p}x 3-1 a 3
XADD {p}x MAXLEN 2 4-1 a 4
XRANGE {p}x - +
XADD {p}x MAXLEN 0 5-1 a 5
XLEN {p}x
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-09", "XADD MAXLEN = trims exactly", @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XADD {p}x 3-1 a 3
XADD {p}x MAXLEN = 1 4-1 a 4
XRANGE {p}x - +
XADD {p}x MAXLEN = 5 5-1 a 5
XLEN {p}x
"));
            cases.Add(Parity("T-XST-10", "XADD MAXLEN ~ keeps whole nodes", @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XADD {p}x MAXLEN ~ 3 3-1 a 3
XLEN {p}x
XADD {p}x MAXLEN ~ 100 4-1 a 4
XLEN {p}x
XADD {p}x MAXLEN ~ 0 5-1 a 5
XLEN {p}x
"));
            cases.Add(Parity("T-XST-11", "XADD MINID trims below the id", @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XADD {p}x 3-1 a 3
XADD {p}x MINID 2 4-1 a 4
XRANGE {p}x - +
XADD {p}x MINID = 3-1 5-1 a 5
XRANGE {p}x - +
XADD {p}x MINID 9 6-1 a 6
XLEN {p}x
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-12", "XADD MINID ~ keeps whole nodes", @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XADD {p}x MINID ~ 1 3-1 a 3
XLEN {p}x
XADD {p}x MINID ~ 9 3-2 a 3
XLEN {p}x
XADD {p}x MINID ~ 0 4-1 a 4
XLEN {p}x
"));
            cases.Add(Parity("T-XST-13", "XADD trimming with LIMIT", @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XADD {p}x MAXLEN ~ 0 LIMIT 10 3-1 a 3
XLEN {p}x
XADD {p}x MAXLEN ~ 1 LIMIT 0 4-1 a 4
XLEN {p}x
XADD {p}x MAXLEN 1 LIMIT 1 5-1 a 5
XADD {p}x MINID = 1 LIMIT 1 5-1 a 5
XLEN {p}x
"));

            // XLEN (1).
            cases.Add(Parity("T-XST-14", "XLEN", @"
XLEN {p}x
XADD {p}x 1-1 a 1
XADD {p}x 2-1 a 2
XLEN {p}x
XDEL {p}x 1-1
XLEN {p}x
XDEL {p}x 2-1
XLEN {p}x
EXISTS {p}x
XLEN {p}x extra
"));

            // XRANGE and XREVRANGE (6).
            cases.Add(Parity("T-XST-15", "XRANGE with - and +", Five + @"
XRANGE {p}x - +
XRANGE {p}x 2 3
XRANGE {p}x 2-2 3-1
XRANGE {p}x 3 2
XRANGE {p}missing - +
XRANGE {p}x - -
XRANGE {p}x + +
"));
            cases.Add(Parity("T-XST-16", "XREVRANGE with + and -", Five + @"
XREVRANGE {p}x + -
XREVRANGE {p}x 3 2
XREVRANGE {p}x 2 3
XREVRANGE {p}x 3-1 -
XREVRANGE {p}missing + -
"));
            cases.Add(Parity("T-XST-17", "Exclusive ( bounds", Five + @"
XRANGE {p}x (1-1 +
XRANGE {p}x (2-1 (3-1
XREVRANGE {p}x (3-1 (1-1
XRANGE {p}x (2 +
XRANGE {p}x ( +
XRANGE {p}x (- +
XRANGE {p}x - (+
XRANGE {p}x (18446744073709551615-18446744073709551615 +
XRANGE {p}x - (0-0
"));
            cases.Add(Parity("T-XST-18", "XRANGE and XREVRANGE with COUNT", Five + @"
XRANGE {p}x - + COUNT 2
XREVRANGE {p}x + - COUNT 2
XRANGE {p}x - + COUNT 0
XRANGE {p}x - + COUNT -1
XRANGE {p}x - + COUNT x
XRANGE {p}x - + COUNT
XRANGE {p}x - + COUNT 1 COUNT 3
XRANGE {p}x - + FOO 1
"));
            cases.Add(Parity("T-XST-19", "Incomplete ids as range bounds", Five + @"
XRANGE {p}x 2 2
XREVRANGE {p}x 2 2
XRANGE {p}x 1-2 +
XRANGE {p}x 0 1
XRANGE {p}x 1 18446744073709551615
"));
            cases.Add(Parity("T-XST-20", "XRANGE argument errors", Five + @"
XRANGE {p}x a +
XRANGE {p}x - b
XRANGE {p}x 1-a +
XRANGE {p}x
XREVRANGE {p}x +
XRANGE {p}x 18446744073709551616 +
"));

            // XDEL (2).
            cases.Add(Parity("T-XST-21", "XDEL removes entries and counts them", Five + @"
XDEL {p}x 2-1 2-2 9-9
XRANGE {p}x - +
XDEL {p}x 2-1
XDEL {p}missing 1-1
XDEL {p}x 3
XDEL {p}x abc
XDEL {p}x
XLEN {p}x
"));
            cases.Add(Parity("T-XST-22", "XDEL of every entry keeps the stream and records the max deleted id", Five + @"
XDEL {p}x 1-1 2-1 2-2 3-1 4-1
EXISTS {p}x
XLEN {p}x
XINFO STREAM {p}x
XADD {p}x 4-1 f v
XADD {p}x 4-2 f v
XINFO STREAM {p}x
"));

            // XTRIM (4).
            cases.Add(Parity("T-XST-23", "XTRIM MAXLEN", Five + @"
XTRIM {p}x MAXLEN 3
XRANGE {p}x - +
XTRIM {p}x MAXLEN = 3
XTRIM {p}x MAXLEN 0
XLEN {p}x
EXISTS {p}x
XTRIM {p}missing MAXLEN 0
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-24", "XTRIM MINID", Five + @"
XTRIM {p}x MINID 2-2
XRANGE {p}x - +
XTRIM {p}x MINID 2
XTRIM {p}x MINID = 4
XRANGE {p}x - +
XTRIM {p}x MINID 0
"));
            cases.Add(Parity("T-XST-25", "XTRIM approximate forms and LIMIT", Five + @"
XTRIM {p}x MAXLEN ~ 5
XTRIM {p}x MINID ~ 1
XTRIM {p}x MAXLEN ~ 5 LIMIT 10
XTRIM {p}x MAXLEN ~ 0 LIMIT 0
XLEN {p}x
"));
            cases.Add(Parity("T-XST-26", "XTRIM argument errors", Five + @"
XTRIM {p}x
XTRIM {p}x MAXLEN
XTRIM {p}x FOO 1
XTRIM {p}x MAXLEN -1
XTRIM {p}x MAXLEN 1 LIMIT 1
XTRIM {p}x MAXLEN ~ 1 LIMIT x
XTRIM {p}x MINID x
XTRIM {p}x MAXLEN 1 MINID 1
XLEN {p}x
"));

            // XSETID (4).
            cases.Add(Parity("T-XST-27", "XSETID moves the last id", Five + @"
XSETID {p}x 10-1
XINFO STREAM {p}x
@type XADD {p}x * f v
XADD {p}x 10-1 f v
XADD {p}x 10-2 f v
XSETID {p}x 10-2
XSETID {p}missing 1-1
"));
            cases.Add(Parity("T-XST-28", "XSETID with ENTRIESADDED and MAXDELETEDID", Five + @"
XSETID {p}x 9-9 ENTRIESADDED 50 MAXDELETEDID 8-8
XINFO STREAM {p}x
XSETID {p}x 9-9 ENTRIESADDED 5
XINFO STREAM {p}x
XDEL {p}x 1-1 2-1 2-2 3-1 4-1
XSETID {p}x 9-9 ENTRIESADDED 5 MAXDELETEDID 9-9
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-29", "XSETID below the top entry is refused", Five + @"
XSETID {p}x 4-0
XSETID {p}x 1-1
XSETID {p}x 4-1
XDEL {p}x 4-1
XSETID {p}x 3-1
XSETID {p}x 3-2
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-30", "XSETID argument errors", Five + @"
XSETID {p}x 9-9 ENTRIESADDED 2
XSETID {p}x 9-9 ENTRIESADDED -1
XSETID {p}x 9-9 MAXDELETEDID 10-0
XSETID {p}x 9-9 ENTRIESADDED x
XSETID {p}x 9-9 MAXDELETEDID y
XSETID {p}x abc
XSETID {p}x 9-9 FOO 1
XSETID {p}x
XSETID {p}x 0-0
XINFO STREAM {p}x
"));

            // Non-blocking XREAD (5).
            cases.Add(Parity("T-XST-31", "XREAD with COUNT", Five + @"
XREAD STREAMS {p}x 0
XREAD COUNT 2 STREAMS {p}x 0
XREAD COUNT 2 STREAMS {p}x 2-1
XREAD COUNT 0 STREAMS {p}x 0
XREAD STREAMS {p}x 4-1
XREAD STREAMS {p}missing 0
"));
            cases.Add(Parity("T-XST-32", "XREAD over multiple streams", Five + @"
XADD {p}y 1-1 g 1
XADD {p}y 7-1 g 2
XREAD COUNT 10 STREAMS {p}x {p}y 2 1-1
XREAD STREAMS {p}x {p}missing {p}y 0 0 0
XREAD STREAMS {p}x {p}y 4-1 7-1
XREAD STREAMS {p}x {p}y 0
XREAD STREAMS {p}x
"));
            cases.Add(Parity("T-XST-33", "XREAD with $ returns nothing without BLOCK", Five + @"
XREAD STREAMS {p}x $
XREAD COUNT 1 STREAMS {p}x {p}missing $ $
"));
            cases.Add(Parity("T-XST-34", "XREAD with + returns the last entry", Five + @"
XREAD STREAMS {p}x +
XREAD COUNT 5 STREAMS {p}x {p}missing + +
XADD {p}y 1-1 g 1
XREAD STREAMS {p}x {p}y + 0
XDEL {p}y 1-1
XREAD STREAMS {p}y +
"));
            cases.Add(Parity("T-XST-35", "XREAD argument errors", Five + @"
XREAD
XREAD COUNT 1
XREAD STREAMS
XREAD COUNT x STREAMS {p}x 0
XREAD STREAMS {p}x abc
XREAD FOO STREAMS {p}x 0
XREAD STREAMS {p}x >
XREAD COUNT -1 STREAMS {p}x 0
SET {p}s v
XREAD STREAMS {p}s 0
"));

            // XINFO STREAM (2).
            cases.Add(Parity("T-XST-36", "XINFO STREAM fields equal Redis", Five + @"
XINFO STREAM {p}x
XGROUP CREATE {p}x g 0
XINFO STREAM {p}x
XDEL {p}x 1-1
XINFO STREAM {p}x
XADD {p}e 1-1 f v
XDEL {p}e 1-1
XINFO STREAM {p}e
XINFO STREAM {p}missing
XINFO STREAM {p}x FOO
XINFO STREAM
XINFO HELP
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XST-37", "T-XST-37: XINFO STREAM FULL fields equal Redis", Five + @"
XINFO STREAM {p}x FULL
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g alice COUNT 2 STREAMS {p}x >
XREADGROUP GROUP g bob COUNT 1 STREAMS {p}x >
@mask XINFO STREAM {p}x FULL
@mask XINFO STREAM {p}x FULL COUNT 1
@mask XINFO STREAM {p}x FULL COUNT 0
XINFO STREAM {p}x FULL COUNT x
@mask XINFO STREAM {p}x FULL COUNT -1
"));

            // Engine-level cases (38, 41 to 45).
            RespStreamEngineCases.AddStreamCases(cases, SuiteId);

            // TYPE and WRONGTYPE (2).
            cases.Add(Parity("T-XST-39", "TYPE stream and OBJECT ENCODING", Five + @"
TYPE {p}x
OBJECT ENCODING {p}x
XDEL {p}x 1-1 2-1 2-2 3-1 4-1
TYPE {p}x
"));
            cases.Add(Parity("T-XST-40", "WRONGTYPE for every stream command", @"
SET {p}s v
XADD {p}s 1-1 f v
XLEN {p}s
XRANGE {p}s - +
XREVRANGE {p}s + -
XDEL {p}s 1-1
XTRIM {p}s MAXLEN 1
XSETID {p}s 1-1
XREAD STREAMS {p}s 0
XINFO STREAM {p}s
XGROUP CREATE {p}s g $
XGROUP CREATECONSUMER {p}s g c
XREADGROUP GROUP g c STREAMS {p}s >
XACK {p}s g 1-1
XPENDING {p}s g
XCLAIM {p}s g c 0 1-1
XAUTOCLAIM {p}s g c 0 0
XINFO GROUPS {p}s
XINFO CONSUMERS {p}s g
XADD {p}x 1-1 f v
GET {p}x
LPUSH {p}x a
HSET {p}x a b
"));

            // Parity script blocks (5).
            cases.Add(Parity("T-XST-46", "Parity block: building and reading a stream", @"
XADD {p}log 1700000000000-0 level info msg start
XADD {p}log 1700000000000-* level warn msg disk
XADD {p}log 1700000000001-0 level info msg ok
XADD {p}log 1700000000005-* level error msg fail code 7
XLEN {p}log
XRANGE {p}log - + COUNT 2
XRANGE {p}log 1700000000000 1700000000000
XREVRANGE {p}log + 1700000000001
XREAD COUNT 2 STREAMS {p}log 1700000000000-0
XREAD STREAMS {p}log 1700000000005-0
XINFO STREAM {p}log
"));
            cases.Add(Parity("T-XST-47", "Parity block: deletes, trims, and the recorded first id", Five + @"
XDEL {p}x 1-1
XINFO STREAM {p}x
XTRIM {p}x MAXLEN 2
XINFO STREAM {p}x
XADD {p}x MAXLEN 1 9-1 z 1
XINFO STREAM {p}x
XDEL {p}x 9-1
XADD {p}x 10-1 z 2
XRANGE {p}x - +
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-48", "Parity block: XSETID then appends", Five + @"
XSETID {p}x 100-0 ENTRIESADDED 20 MAXDELETEDID 50-0
XADD {p}x 100-* a 1
XADD {p}x 99-9 a 2
XADD {p}x 101 a 3
XINFO STREAM {p}x
XTRIM {p}x MINID 100-1
XRANGE {p}x - +
XINFO STREAM {p}x
"));
            cases.Add(Parity("T-XST-49", "Parity block: binary and empty field values", @"
XADD {p}b 1-1 """" """"
XADD {p}b 2-1 ""\x00\xff"" ""a\r\nb""
XADD {p}b 3-1 k ""with space"" k dup
XRANGE {p}b - +
XREVRANGE {p}b + - COUNT 1
XINFO STREAM {p}b
"));
            cases.Add(Parity("T-XST-50", "Parity block: many entries and ranges", Many + @"
XLEN {p}m
XRANGE {p}m 5 7
XRANGE {p}m (10-0 + COUNT 3
XREVRANGE {p}m (20 - COUNT 3
XTRIM {p}m MINID 10
XTRIM {p}m MAXLEN 5
XRANGE {p}m - +
XINFO STREAM {p}m
XREAD COUNT 2 STREAMS {p}m 20-0
"));

            cases.Sort((a, b) => String.CompareOrdinal(a.CaseId, b.CaseId));
            return new TestSuiteDescriptor(SuiteId, "RESP streams (T-XST)", cases);
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Five entries with fixed ids.
        /// </summary>
        internal const string Five = @"
XADD {p}x 1-1 a 1
XADD {p}x 2-1 b 2
XADD {p}x 2-2 c 3
XADD {p}x 3-1 d 4
XADD {p}x 4-1 e 5
";

        /// <summary>
        /// Thirty entries with fixed ids.
        /// </summary>
        internal static string Many
        {
            get
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                for (int i = 1; i <= 30; i++) sb.Append("XADD {p}m ").Append(i).Append("-0 n ").Append(i).Append('\n');
                return "\n" + sb.ToString();
            }
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Parity(string id, string name, string script)
        {
            return StreamParity.Case(SuiteId, id, id + ": " + name, script);
        }

        #endregion
    }
}
