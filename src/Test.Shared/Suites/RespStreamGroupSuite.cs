namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-XGR: stream consumer groups over RESP (per target). Parity scripts against the pinned Redis in RESP2 and
    /// RESP3; lines marked <c>@mask</c> compare everything but clock readings (idle, seen, and delivery times), see
    /// <see cref="StreamParity"/>. Two-node, crash-recovery, and rehydrate cases run at engine level
    /// (<see cref="RespStreamEngineCases"/>).
    /// </summary>
    public static class RespStreamGroupSuite
    {
        #region Private-Members

        private const string SuiteId = "RespStreamGroup";

        /// <summary>
        /// Five entries, a group from the start, and two consumers holding three pending entries.
        /// </summary>
        private const string Pending = RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g alice COUNT 2 STREAMS {p}x >
XREADGROUP GROUP g bob COUNT 1 STREAMS {p}x >
";

        #endregion

        #region Public-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason (for <see cref="TestTarget.Retarget"/>).
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-XGR-42", "Durable only: rehydrate is refused in Memory mode (409 NotSupportedInMode), nothing persists to restore" }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // XGROUP CREATE (5).
            cases.Add(Parity("T-XGR-01", "XGROUP CREATE with $", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g $
XREADGROUP GROUP g c STREAMS {p}x >
XADD {p}x 5-1 f v
XREADGROUP GROUP g c STREAMS {p}x >
XINFO GROUPS {p}x
"));
            cases.Add(Parity("T-XGR-02", "XGROUP CREATE with an id", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 2-1
XREADGROUP GROUP g c STREAMS {p}x >
XGROUP CREATE {p}x h 0-0
XGROUP CREATE {p}x i 99
XINFO GROUPS {p}x
XGROUP CREATE {p}x j abc
XGROUP CREATE {p}x k +
"));
            cases.Add(Parity("T-XGR-03", "XGROUP CREATE with MKSTREAM", @"
XGROUP CREATE {p}x g $
XGROUP CREATE {p}x g $ MKSTREAM
EXISTS {p}x
XLEN {p}x
TYPE {p}x
XINFO STREAM {p}x
XGROUP CREATE {p}y g 5-0 MKSTREAM
XINFO GROUPS {p}y
"));
            cases.Add(Parity("T-XGR-04", "XGROUP CREATE with ENTRIESREAD", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 2-1 ENTRIESREAD 2
XINFO GROUPS {p}x
XGROUP CREATE {p}x h 0 ENTRIESREAD 0
XGROUP CREATE {p}x i $ ENTRIESREAD 99
XINFO GROUPS {p}x
XGROUP CREATE {p}x j 0 ENTRIESREAD -2
XGROUP CREATE {p}x k 0 ENTRIESREAD x
XGROUP CREATE {p}x l 0 ENTRIESREAD -1
XINFO GROUPS {p}x
"));
            cases.Add(Parity("T-XGR-05", "XGROUP CREATE refuses a duplicate group", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XGROUP CREATE {p}x g 0
XGROUP CREATE {p}x g $ MKSTREAM
XGROUP CREATE {p}x
XGROUP CREATE {p}x g 0 FOO
XGROUP
XGROUP FOO {p}x g
XGROUP HELP
"));

            // CREATECONSUMER, DELCONSUMER, DESTROY, SETID (4).
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-06", "T-XGR-06: XGROUP CREATECONSUMER", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XGROUP CREATECONSUMER {p}x g alice
XGROUP CREATECONSUMER {p}x g alice
@mask XINFO CONSUMERS {p}x g
XGROUP CREATECONSUMER {p}x nogroup alice
XGROUP CREATECONSUMER {p}missing g alice
XGROUP CREATECONSUMER {p}x g
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-07", "T-XGR-07: XGROUP DELCONSUMER returns its pending count", Pending + @"
XGROUP DELCONSUMER {p}x g alice
XGROUP DELCONSUMER {p}x g alice
XGROUP DELCONSUMER {p}x g nobody
@mask XINFO CONSUMERS {p}x g
XPENDING {p}x g
XGROUP DELCONSUMER {p}x nogroup bob
XGROUP DELCONSUMER {p}missing g bob
"));
            cases.Add(Parity("T-XGR-08", "XGROUP DESTROY", Pending + @"
XGROUP DESTROY {p}x g
XGROUP DESTROY {p}x g
XINFO GROUPS {p}x
XREADGROUP GROUP g alice STREAMS {p}x >
XGROUP DESTROY {p}missing g
"));
            cases.Add(Parity("T-XGR-09", "XGROUP SETID with and without ENTRIESREAD", Pending + @"
XGROUP SETID {p}x g 0
XINFO GROUPS {p}x
XGROUP SETID {p}x g $
XINFO GROUPS {p}x
XGROUP SETID {p}x g 2-1 ENTRIESREAD 2
XINFO GROUPS {p}x
XGROUP SETID {p}x g 2-1 ENTRIESREAD -5
XGROUP SETID {p}x nogroup 0
XGROUP SETID {p}missing g 0
XGROUP SETID {p}x g abc
XREADGROUP GROUP g carol STREAMS {p}x >
"));

            // XREADGROUP (5).
            cases.Add(Parity("T-XGR-10", "XREADGROUP with > delivers new entries once", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g alice STREAMS {p}x >
XREADGROUP GROUP g alice STREAMS {p}x >
XREADGROUP GROUP g bob STREAMS {p}x >
XADD {p}x 9-1 f v
XREADGROUP GROUP g bob STREAMS {p}x >
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-11", "XREADGROUP with history ids reads the consumer's pending entries", Pending + @"
XREADGROUP GROUP g alice STREAMS {p}x 0
XREADGROUP GROUP g alice STREAMS {p}x 1-1
XREADGROUP GROUP g bob STREAMS {p}x 0-0
XREADGROUP GROUP g carol STREAMS {p}x 0
XACK {p}x g 1-1
XREADGROUP GROUP g alice STREAMS {p}x 0
XDEL {p}x 2-1
XREADGROUP GROUP g alice STREAMS {p}x 0
XREADGROUP GROUP g alice STREAMS {p}x $
"));
            cases.Add(Parity("T-XGR-12", "XREADGROUP with COUNT and several streams", RespStreamSuite.Five + @"
XADD {p}y 1-1 g 1
XADD {p}y 2-1 g 2
XGROUP CREATE {p}x g 0
XGROUP CREATE {p}y g 0
XREADGROUP GROUP g c COUNT 1 STREAMS {p}x {p}y > >
XREADGROUP GROUP g c COUNT 3 STREAMS {p}x {p}y > >
XREADGROUP GROUP g c COUNT 2 STREAMS {p}x {p}y 0 0
XREADGROUP GROUP g c COUNT 0 STREAMS {p}x >
XREADGROUP GROUP g c STREAMS {p}x {p}y > >
"));
            cases.Add(Parity("T-XGR-13", "XREADGROUP NOACK skips the pending list", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g c COUNT 2 NOACK STREAMS {p}x >
XPENDING {p}x g
XREADGROUP GROUP g c STREAMS {p}x 0
XINFO GROUPS {p}x
XREADGROUP GROUP g c NOACK STREAMS {p}x >
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-14", "XREADGROUP errors: missing group, key, and arguments", RespStreamSuite.Five + @"
XREADGROUP GROUP nogroup c STREAMS {p}x >
XREADGROUP GROUP g c STREAMS {p}missing >
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g c STREAMS {p}x {p}missing > >
XREADGROUP GROUP g STREAMS {p}x >
XREADGROUP STREAMS {p}x >
XREADGROUP GROUP g c STREAMS {p}x
XREADGROUP GROUP g c STREAMS {p}x +
XREADGROUP GROUP g c COUNT x STREAMS {p}x >
XREADGROUP GROUP g c FOO STREAMS {p}x >
"));

            // XACK (2).
            cases.Add(Parity("T-XGR-15", "XACK counts acknowledged entries", Pending + @"
XACK {p}x g 1-1
XACK {p}x g 1-1
XACK {p}x g 2-1 2-2 9-9
XPENDING {p}x g
XACK {p}x nogroup 1-1
XACK {p}missing g 1-1
"));
            cases.Add(Parity("T-XGR-16", "XACK argument errors and acked deleted entries", Pending + @"
XACK {p}x g abc
XACK {p}x g
XDEL {p}x 1-1
XACK {p}x g 1-1
XPENDING {p}x g
"));

            // XPENDING (5).
            cases.Add(Parity("T-XGR-17", "XPENDING summary", Pending + @"
XPENDING {p}x g
XGROUP CREATE {p}x empty $
XPENDING {p}x empty
XPENDING {p}x nogroup
XPENDING {p}missing g
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-18", "T-XGR-18: XPENDING extended form", Pending + @"
@mask XPENDING {p}x g - + 10
@mask XPENDING {p}x g - + 2
@mask XPENDING {p}x g 2-1 + 10
XPENDING {p}x g - + 0
XPENDING {p}x g - + -1
XPENDING {p}x g - +
XPENDING {p}x g - + x
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-19", "T-XGR-19: XPENDING with IDLE", Pending + @"
@mask XPENDING {p}x g IDLE 0 - + 10
XPENDING {p}x g IDLE 3600000 - + 10
XCLAIM {p}x g alice 0 1-1 IDLE 7200000
@mask XPENDING {p}x g IDLE 3600000 - + 10
@mask XPENDING {p}x g IDLE -1 - + 10
XPENDING {p}x g IDLE x - + 10
XPENDING {p}x g IDLE 0
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-20", "T-XGR-20: XPENDING with a consumer filter", Pending + @"
@mask XPENDING {p}x g - + 10 alice
@mask XPENDING {p}x g - + 10 bob
XPENDING {p}x g - + 10 nobody
@mask XPENDING {p}x g IDLE 0 - + 1 alice
@mask XPENDING {p}x g - + 10 alice extra
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-21", "T-XGR-21: XPENDING ranges and exclusive bounds", Pending + @"
@mask XPENDING {p}x g (1-1 + 10
@mask XPENDING {p}x g - (2-2 10
@mask XPENDING {p}x g 2 2 10
XPENDING {p}x g 3 4 10
XPENDING {p}x g + - 10
XPENDING {p}x g abc + 10
"));

            // XCLAIM (7).
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-22", "T-XGR-22: XCLAIM moves entries past the min idle time", Pending + @"
XCLAIM {p}x g carol 0 1-1 2-2
@mask XPENDING {p}x g - + 10
XCLAIM {p}x g carol 3600000 2-1
XCLAIM {p}x g carol 0 9-9
XCLAIM {p}x g carol 0 3-1
XCLAIM {p}x nogroup carol 0 1-1
XCLAIM {p}missing g carol 0 1-1
XCLAIM {p}x g carol x 1-1
XCLAIM {p}x g carol 0 abc
@mask XINFO CONSUMERS {p}x g
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-23", "T-XGR-23: XCLAIM IDLE sets the idle time", Pending + @"
XCLAIM {p}x g carol 0 1-1 IDLE 5000000
@mask XPENDING {p}x g IDLE 4000000 - + 10
XCLAIM {p}x g carol 0 2-1 IDLE -1
XCLAIM {p}x g carol 0 2-1 IDLE x
@mask XPENDING {p}x g - + 10
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-24", "T-XGR-24: XCLAIM TIME sets the delivery time", Pending + @"
XCLAIM {p}x g carol 0 1-1 TIME 1000
@mask XPENDING {p}x g IDLE 1000000 - + 10
XCLAIM {p}x g carol 0 2-1 TIME x
XCLAIM {p}x g carol 0 2-1 TIME -5
@mask XPENDING {p}x g - + 10
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-25", "T-XGR-25: XCLAIM RETRYCOUNT sets the delivery count", Pending + @"
XCLAIM {p}x g carol 0 1-1 RETRYCOUNT 7
@mask XPENDING {p}x g - + 10
XCLAIM {p}x g carol 0 1-1 JUSTID RETRYCOUNT 3
@mask XPENDING {p}x g - + 10
XCLAIM {p}x g carol 0 1-1 RETRYCOUNT -1
XCLAIM {p}x g carol 0 1-1 RETRYCOUNT x
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-26", "T-XGR-26: XCLAIM FORCE creates pending entries", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XCLAIM {p}x g carol 0 1-1
XCLAIM {p}x g carol 0 1-1 2-1 FORCE
@mask XPENDING {p}x g - + 10
XCLAIM {p}x g carol 0 9-9 FORCE
XPENDING {p}x g
@mask XINFO CONSUMERS {p}x g
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-27", "T-XGR-27: XCLAIM JUSTID keeps the delivery count", Pending + @"
XCLAIM {p}x g carol 0 1-1 2-1 JUSTID
@mask XPENDING {p}x g - + 10
XCLAIM {p}x g dave 0 1-1
@mask XPENDING {p}x g - + 10
XDEL {p}x 2-2
XCLAIM {p}x g dave 0 2-2 JUSTID
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-28", "XCLAIM LASTID moves the group's last delivered id", Pending + @"
XCLAIM {p}x g carol 0 1-1 LASTID 4-1
XINFO GROUPS {p}x
XCLAIM {p}x g carol 0 1-1 LASTID 2-1
XINFO GROUPS {p}x
XCLAIM {p}x g carol 0 1-1 LASTID abc
XCLAIM {p}x g carol 0 1-1 FOO
XREADGROUP GROUP g c STREAMS {p}x >
"));

            // XAUTOCLAIM (4).
            cases.Add(Parity("T-XGR-29", "XAUTOCLAIM with COUNT returns a cursor", Pending + @"
XAUTOCLAIM {p}x g carol 0 0 COUNT 1
XAUTOCLAIM {p}x g carol 0 2-1 COUNT 1
XAUTOCLAIM {p}x g carol 0 0 COUNT 10
XAUTOCLAIM {p}x g carol 0 0
XAUTOCLAIM {p}x g carol 3600000 0
XAUTOCLAIM {p}x g carol 0 (1-1 COUNT 5
"));
            cases.Add(Parity("T-XGR-30", "XAUTOCLAIM JUSTID", Pending + @"
XAUTOCLAIM {p}x g carol 0 0 JUSTID
XAUTOCLAIM {p}x g dave 0 0 COUNT 2 JUSTID
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-31", "XAUTOCLAIM reports deleted entries", Pending + @"
XDEL {p}x 1-1 2-2
XAUTOCLAIM {p}x g carol 0 0
XPENDING {p}x g
XAUTOCLAIM {p}x g carol 0 0 JUSTID
XTRIM {p}x MAXLEN 0
XAUTOCLAIM {p}x g dave 0 0
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-32", "XAUTOCLAIM argument errors", Pending + @"
XAUTOCLAIM {p}x g carol 0 0 COUNT 0
XAUTOCLAIM {p}x g carol 0 0 COUNT -1
XAUTOCLAIM {p}x g carol 0 0 COUNT x
XAUTOCLAIM {p}x g carol x 0
XAUTOCLAIM {p}x g carol 0 abc
XAUTOCLAIM {p}x nogroup carol 0 0
XAUTOCLAIM {p}missing g carol 0 0
XAUTOCLAIM {p}x g carol 0 0 FOO
XAUTOCLAIM {p}x g carol 0
"));

            // XINFO GROUPS lag and entries-read (4).
            cases.Add(Parity("T-XGR-33", "XINFO GROUPS lag and entries-read", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XINFO GROUPS {p}x
XREADGROUP GROUP g c COUNT 2 STREAMS {p}x >
XINFO GROUPS {p}x
XREADGROUP GROUP g c STREAMS {p}x >
XINFO GROUPS {p}x
XADD {p}x 5-1 f v
XINFO GROUPS {p}x
XGROUP CREATE {p}x mid 2-2
XINFO GROUPS {p}x
"));
            cases.Add(Parity("T-XGR-34", "XINFO GROUPS after XDEL", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g c COUNT 2 STREAMS {p}x >
XDEL {p}x 3-1
XINFO GROUPS {p}x
XREADGROUP GROUP g c COUNT 1 STREAMS {p}x >
XINFO GROUPS {p}x
XREADGROUP GROUP g c STREAMS {p}x >
XINFO GROUPS {p}x
XDEL {p}x 1-1
XINFO GROUPS {p}x
"));
            cases.Add(Parity("T-XGR-35", "XINFO GROUPS after XTRIM", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XGROUP CREATE {p}x h 0
XREADGROUP GROUP h c COUNT 1 STREAMS {p}x >
XTRIM {p}x MAXLEN 3
XINFO GROUPS {p}x
XREADGROUP GROUP g c COUNT 1 STREAMS {p}x >
XINFO GROUPS {p}x
XTRIM {p}x MAXLEN 0
XINFO GROUPS {p}x
"));
            cases.Add(Parity("T-XGR-36", "XINFO GROUPS errors and the unknown lag", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XSETID {p}x 9-9 ENTRIESADDED 50
XINFO GROUPS {p}x
XGROUP SETID {p}x g 2-1
XINFO GROUPS {p}x
XINFO GROUPS {p}missing
XINFO GROUPS
XINFO GROUPS {p}x extra
"));

            // XINFO CONSUMERS (2).
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-37", "T-XGR-37: XINFO CONSUMERS", Pending + @"
@mask XINFO CONSUMERS {p}x g
XACK {p}x g 1-1
@mask XINFO CONSUMERS {p}x g
XGROUP CREATECONSUMER {p}x g zed
@mask XINFO CONSUMERS {p}x g
"));
            cases.Add(Parity("T-XGR-38", "XINFO CONSUMERS errors", Pending + @"
XINFO CONSUMERS {p}x nogroup
XINFO CONSUMERS {p}missing g
XINFO CONSUMERS {p}x
XINFO CONSUMERS {p}x g extra
XINFO FOO
"));

            // Delivery counts (1).
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-39", "T-XGR-39: Delivery counts increment on every delivery", Pending + @"
XREADGROUP GROUP g alice STREAMS {p}x 0
XREADGROUP GROUP g alice STREAMS {p}x 0
@mask XPENDING {p}x g - + 10
XCLAIM {p}x g bob 0 1-1
@mask XPENDING {p}x g - + 10
XAUTOCLAIM {p}x g carol 0 0
@mask XPENDING {p}x g - + 10
@mask XINFO STREAM {p}x FULL
"));

            // Engine-level cases (40 to 42).
            RespStreamEngineCases.AddGroupCases(cases, SuiteId);

            // Parity script blocks (8).
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-43", "T-XGR-43: Parity block: a work queue", @"
XGROUP CREATE {p}q workers $ MKSTREAM
XADD {p}q 1-1 job a
XADD {p}q 2-1 job b
XADD {p}q 3-1 job c
XREADGROUP GROUP workers w1 COUNT 1 STREAMS {p}q >
XREADGROUP GROUP workers w2 COUNT 1 STREAMS {p}q >
XACK {p}q workers 1-1
XREADGROUP GROUP workers w1 COUNT 5 STREAMS {p}q >
XPENDING {p}q workers
@mask XPENDING {p}q workers - + 10
XINFO GROUPS {p}q
@mask XINFO CONSUMERS {p}q workers
XACK {p}q workers 2-1 3-1
XPENDING {p}q workers
XINFO GROUPS {p}q
"));
            cases.Add(Parity("T-XGR-44", "Parity block: two groups at different positions", RespStreamSuite.Five + @"
XGROUP CREATE {p}x a 0
XGROUP CREATE {p}x b 2-2
XREADGROUP GROUP a c1 COUNT 3 STREAMS {p}x >
XREADGROUP GROUP b c1 STREAMS {p}x >
XINFO GROUPS {p}x
XINFO STREAM {p}x
XGROUP DESTROY {p}x a
XINFO STREAM {p}x
XADD {p}x 6-1 f v
XINFO GROUPS {p}x
"));
            cases.Add(Parity("T-XGR-45", "Parity block: claims and acks", Pending + @"
XCLAIM {p}x g bob 0 1-1 JUSTID
XAUTOCLAIM {p}x g carol 0 0 COUNT 2
XACK {p}x g 2-2
XPENDING {p}x g
XAUTOCLAIM {p}x g alice 0 0 JUSTID
XPENDING {p}x g
XGROUP DELCONSUMER {p}x g alice
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-46", "Parity block: entries-read through deletes and trims", Many + @"
XGROUP CREATE {p}m g 0
XREADGROUP GROUP g c COUNT 5 STREAMS {p}m >
XDEL {p}m 10-0
XINFO GROUPS {p}m
XREADGROUP GROUP g c COUNT 10 STREAMS {p}m >
XINFO GROUPS {p}m
XTRIM {p}m MINID 20
XINFO GROUPS {p}m
XGROUP SETID {p}m g 25-0
XINFO GROUPS {p}m
XGROUP SETID {p}m g 25-0 ENTRIESREAD 25
XINFO GROUPS {p}m
"));
            cases.Add(Parity("T-XGR-47", "Parity block: NOACK and history", RespStreamSuite.Five + @"
XGROUP CREATE {p}x g 0
XREADGROUP GROUP g c COUNT 2 STREAMS {p}x >
XREADGROUP GROUP g c COUNT 2 NOACK STREAMS {p}x >
XREADGROUP GROUP g c STREAMS {p}x 0
XACK {p}x g 1-1 2-1
XREADGROUP GROUP g c STREAMS {p}x 0
XPENDING {p}x g
"));
            cases.Add(Parity("T-XGR-48", "Parity block: MKSTREAM, empty stream, and group reads", @"
XGROUP CREATE {p}e g 0 MKSTREAM
XREADGROUP GROUP g c STREAMS {p}e >
XINFO GROUPS {p}e
XADD {p}e 1-1 f v
XREADGROUP GROUP g c STREAMS {p}e >
XDEL {p}e 1-1
XREADGROUP GROUP g c STREAMS {p}e 0
XAUTOCLAIM {p}e g c 0 0
XINFO STREAM {p}e
"));
            cases.Add(Parity("T-XGR-49", "Parity block: XACKDEL, XDELEX, and trim policies", Pending + @"
XACKDEL {p}x g IDS 1 1-1
XPENDING {p}x g
XDELEX {p}x ACKED IDS 2 2-1 3-1
XDELEX {p}x KEEPREF IDS 1 2-2
XPENDING {p}x g
XTRIM {p}x MAXLEN 0 ACKED
XLEN {p}x
XTRIM {p}x MAXLEN 0 DELREF
XPENDING {p}x g
"));
            cases.Add(StreamParity.Case(SuiteId, "T-XGR-50", "T-XGR-50: Parity block: XINFO STREAM FULL with groups", Pending + @"
XACK {p}x g 2-1
XGROUP CREATE {p}x other 3-1
XREADGROUP GROUP other zed STREAMS {p}x >
@mask XINFO STREAM {p}x FULL
@mask XINFO STREAM {p}x FULL COUNT 1
XGROUP DESTROY {p}x g
@mask XINFO STREAM {p}x FULL
"));

            cases.Sort((a, b) => String.CompareOrdinal(a.CaseId, b.CaseId));
            return new TestSuiteDescriptor(SuiteId, "RESP stream consumer groups (T-XGR)", cases);
        }

        #endregion

        #region Private-Members-Scripts

        private static string Many
        {
            get
            {
                return RespStreamSuite.Many;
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
