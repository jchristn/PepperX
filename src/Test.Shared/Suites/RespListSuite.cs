namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-LST: the list family over RESP (per target). Every deterministic reply is a parity script against the pinned
    /// Redis in RESP2 and RESP3; events, concurrency, budgets, the Memory deque, and Durable renumbering are cases on
    /// the target. Blocking list commands are T-BLK (M12).
    /// </summary>
    public static class RespListSuite
    {
        private const string SuiteId = "RespList";

        /// <summary>
        /// Build the suite for the Durable target.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return Build(TestTargetEnum.Durable);
        }

        /// <summary>
        /// Build the suite for a target: the Memory deque case runs only on Memory and the Durable renumbering
        /// cases only on Durable (retarget the Memory build with <see cref="TestTarget.Retarget"/>).
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddPushPop(cases);
            AddReads(cases);
            AddEdits(cases);
            AddWrongType(cases);
            AddTargetCases(cases, target);
            AddBlocks(cases);
            AddRenumbering(cases, target);
            return new TestSuiteDescriptor(SuiteId, "RESP lists (T-LST)", cases);
        }

        private static void P(List<TestCaseDescriptor> cases, string id, string name, string script)
        {
            cases.Add(RedisParityRunner.Case(SuiteId, id, id + ": " + name, script));
        }

        private static void AddPushPop(List<TestCaseDescriptor> cases)
        {
            P(cases, "T-LST-01", "LPUSH several elements reverses them", @"
LPUSH {p}l a b c
LRANGE {p}l 0 -1
LPUSH {p}l d
LRANGE {p}l 0 -1
TYPE {p}l
OBJECT ENCODING {p}l
");
            P(cases, "T-LST-02", "RPUSH several elements keeps their order", @"
RPUSH {p}l a b c
RPUSH {p}l d e
LRANGE {p}l 0 -1
LLEN {p}l
");
            P(cases, "T-LST-03", "Pushes return the new length and keep duplicates and empty strings", @"
RPUSH {p}l a a """" a
LPUSH {p}l """"
LRANGE {p}l 0 -1
LLEN {p}l
");
            P(cases, "T-LST-04", "LPUSHX and RPUSHX on a missing key create nothing", @"
LPUSHX {p}l a
RPUSHX {p}l a b
EXISTS {p}l
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-05", "LPUSHX and RPUSHX on an existing list", @"
RPUSH {p}l m
LPUSHX {p}l a b
RPUSHX {p}l y z
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-06", "Push arity errors", @"
LPUSH {p}l
RPUSH {p}l
LPUSHX {p}l
RPUSHX {p}l
EXISTS {p}l
");
            P(cases, "T-LST-07", "Pushes of long and numeric elements", @"
RPUSH {p}l 1 -2 3.5 9223372036854775807 18446744073709551616 xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
LRANGE {p}l 0 -1
LINDEX {p}l 3
OBJECT ENCODING {p}l
");
            P(cases, "T-LST-08", "Push commands are case-insensitive and mix with each other", @"
lpush {p}l a
rpush {p}l b
LpUsHx {p}l c
rPuShX {p}l d
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-09", "LPOP without a count", @"
RPUSH {p}l a b c
LPOP {p}l
LPOP {p}l
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-10", "RPOP without a count", @"
RPUSH {p}l a b c
RPOP {p}l
RPOP {p}l
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-11", "LPOP with a count", @"
RPUSH {p}l a b c d e
LPOP {p}l 2
LPOP {p}l 1
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-12", "RPOP with a count", @"
RPUSH {p}l a b c d e
RPOP {p}l 2
RPOP {p}l 1
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-13", "Pop with a count larger than the list", @"
RPUSH {p}l a b c
LPOP {p}l 10
EXISTS {p}l
RPUSH {p}l a b c
RPOP {p}l 10
EXISTS {p}l
");
            P(cases, "T-LST-14", "Pop with a zero count", @"
RPUSH {p}l a b
LPOP {p}l 0
RPOP {p}l 0
LLEN {p}l
");
            P(cases, "T-LST-15", "Pops on a missing key give the nil forms", @"
LPOP {p}missing
RPOP {p}missing
LPOP {p}missing 2
RPOP {p}missing 0
LPOP {p}missing 0
");
            P(cases, "T-LST-16", "Pop with a negative count", @"
RPUSH {p}l a
LPOP {p}l -1
RPOP {p}l -1
LPOP {p}missing -1
LLEN {p}l
");
            P(cases, "T-LST-17", "Pop with a count that is not an integer", @"
RPUSH {p}l a
LPOP {p}l x
RPOP {p}l 1.5
LPOP {p}l 9223372036854775808
LPOP {p}l 9223372036854775807
EXISTS {p}l
");
            P(cases, "T-LST-18", "Pop arity errors", @"
RPUSH {p}l a b
LPOP {p}l 1 2
RPOP {p}l 1 2
LPOP
RPOP
LLEN {p}l
");
            P(cases, "T-LST-19", "The last pop deletes the key", @"
RPUSH {p}l a b
LPOP {p}l
RPOP {p}l
EXISTS {p}l
TYPE {p}l
LLEN {p}l
RPUSH {p}l c
LPOP {p}l 5
EXISTS {p}l
");
            P(cases, "T-LST-20", "LLEN of lists and missing keys", @"
LLEN {p}missing
RPUSH {p}l a b c
LLEN {p}l
LPOP {p}l
LLEN {p}l
");
            P(cases, "T-LST-21", "LLEN arity", @"
LLEN
LLEN {p}l x
");
            P(cases, "T-LST-22", "LRANGE whole list and slices", @"
RPUSH {p}l a b c d e f
LRANGE {p}l 0 -1
LRANGE {p}l 0 0
LRANGE {p}l 1 3
LRANGE {p}l 2 2
LRANGE {p}l 5 5
");
            P(cases, "T-LST-23", "LRANGE negative indexes", @"
RPUSH {p}l a b c d e f
LRANGE {p}l -3 -1
LRANGE {p}l -100 1
LRANGE {p}l -1 -1
LRANGE {p}l -6 -6
LRANGE {p}l 2 -2
");
            P(cases, "T-LST-24", "LRANGE out of range and inverted", @"
RPUSH {p}l a b c
LRANGE {p}l 3 10
LRANGE {p}l 2 1
LRANGE {p}l -1 -2
LRANGE {p}l 0 100
LRANGE {p}l -100 -50
LRANGE {p}l 9223372036854775807 9223372036854775807
LRANGE {p}l -9223372036854775808 9223372036854775807
");
            P(cases, "T-LST-25", "LRANGE of a missing key", @"
LRANGE {p}missing 0 -1
LRANGE {p}missing 5 1
");
            P(cases, "T-LST-26", "LRANGE argument errors", @"
RPUSH {p}l a
LRANGE {p}l x 1
LRANGE {p}l 0 y
LRANGE {p}l 0 1.5
LRANGE {p}l 0 9223372036854775808
LRANGE {p}l 0
LRANGE {p}l 0 1 2
");
            P(cases, "T-LST-27", "LINDEX within range", @"
RPUSH {p}l a b c
LINDEX {p}l 0
LINDEX {p}l 2
LINDEX {p}l -1
LINDEX {p}l -3
");
            P(cases, "T-LST-28", "LINDEX out of range and on a missing key", @"
RPUSH {p}l a b c
LINDEX {p}l 3
LINDEX {p}l -4
LINDEX {p}l 9223372036854775807
LINDEX {p}missing 0
");
            P(cases, "T-LST-29", "LINDEX argument errors", @"
RPUSH {p}l a
LINDEX {p}l x
LINDEX {p}l 1.0
LINDEX {p}l
LINDEX {p}l 0 1
");
        }

        private static void AddReads(List<TestCaseDescriptor> cases)
        {
            P(cases, "T-LST-30", "LSET replaces elements", @"
RPUSH {p}l a b c
LSET {p}l 0 x
LSET {p}l -1 z
LSET {p}l 1 """"
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-31", "LSET out of range", @"
RPUSH {p}l a b c
LSET {p}l 3 x
LSET {p}l -4 x
LSET {p}l x y
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-32", "LSET and LINDEX look at the key before the index", @"
LSET {p}missing 0 x
EXISTS {p}missing
LSET {p}missing 0
LSET {p}missing x y
LINDEX {p}missing x
SET {p}s v
LSET {p}s x y
LINDEX {p}s x
RPUSH {p}l a
LINDEX {p}l x
LSET {p}l 1.5 y
");
            P(cases, "T-LST-33", "LINSERT BEFORE", @"
RPUSH {p}l a b c b
LINSERT {p}l BEFORE b x
LINSERT {p}l before a first
LINSERT {p}l BEFORE c """"
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-34", "LINSERT AFTER", @"
RPUSH {p}l a b c b
LINSERT {p}l AFTER b x
LINSERT {p}l after c last
LINSERT {p}l AFTER last end
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-35", "LINSERT with a missing pivot or key", @"
RPUSH {p}l a b
LINSERT {p}l BEFORE z x
LINSERT {p}missing BEFORE a x
EXISTS {p}missing
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-36", "LINSERT syntax and arity errors", @"
RPUSH {p}l a
LINSERT {p}l MIDDLE a x
LINSERT {p}missing MIDDLE a x
LINSERT {p}l BEFORE a
LINSERT {p}l BEFORE a x y
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-37", "LREM with a positive count removes from the head", @"
RPUSH {p}l a b a c a d a
LREM {p}l 2 a
LRANGE {p}l 0 -1
LREM {p}l 10 a
LRANGE {p}l 0 -1
LREM {p}l 1 zz
");
            P(cases, "T-LST-38", "LREM with a negative count removes from the tail", @"
RPUSH {p}l a b a c a d a
LREM {p}l -2 a
LRANGE {p}l 0 -1
LREM {p}l -1 b
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-39", "LREM with a zero count removes all and can delete the key", @"
RPUSH {p}l a b a
LREM {p}l 0 a
LRANGE {p}l 0 -1
LREM {p}l 0 b
EXISTS {p}l
LREM {p}missing 0 a
LREM {p}l x a
LREM {p}l 0
");
            P(cases, "T-LST-40", "LTRIM keeps a range", @"
RPUSH {p}l a b c d e
LTRIM {p}l 1 3
LRANGE {p}l 0 -1
LTRIM {p}l 0 100
LRANGE {p}l 0 -1
");
            P(cases, "T-LST-41", "LTRIM with negative indexes", @"
RPUSH {p}l a b c d e
LTRIM {p}l -3 -2
LRANGE {p}l 0 -1
RPUSH {p}m a b c d e
LTRIM {p}m -100 -4
LRANGE {p}m 0 -1
");
            P(cases, "T-LST-42", "LTRIM to an empty range deletes the key", @"
RPUSH {p}l a b c
LTRIM {p}l 2 1
EXISTS {p}l
RPUSH {p}m a b c
LTRIM {p}m 5 10
EXISTS {p}m
LTRIM {p}missing 0 1
LTRIM {p}m x 1
LTRIM {p}m 0
");
            P(cases, "T-LST-43", "LPOS finds the first match", @"
RPUSH {p}l a b c b a b
LPOS {p}l b
LPOS {p}l a
LPOS {p}l z
LPOS {p}missing a
");
            P(cases, "T-LST-44", "LPOS RANK", @"
RPUSH {p}l a b c b a b
LPOS {p}l b RANK 2
LPOS {p}l b RANK 3
LPOS {p}l b RANK 4
LPOS {p}l b RANK -1
LPOS {p}l b RANK -3
LPOS {p}l b RANK -4
");
            P(cases, "T-LST-45", "LPOS COUNT", @"
RPUSH {p}l a b c b a b
LPOS {p}l b COUNT 2
LPOS {p}l b COUNT 0
LPOS {p}l b COUNT 10
LPOS {p}l z COUNT 2
LPOS {p}missing a COUNT 2
LPOS {p}l b RANK -1 COUNT 2
");
            P(cases, "T-LST-46", "LPOS MAXLEN", @"
RPUSH {p}l a b c b a b
LPOS {p}l b MAXLEN 1
LPOS {p}l b MAXLEN 2
LPOS {p}l b COUNT 0 MAXLEN 4
LPOS {p}l b RANK -1 MAXLEN 1
LPOS {p}l b RANK -1 MAXLEN 2
LPOS {p}l b MAXLEN 0
");
            P(cases, "T-LST-47", "LPOS option combinations and repeats", @"
RPUSH {p}l a b c b a b
LPOS {p}l b RANK 2 COUNT 2
LPOS {p}l b RANK -2 COUNT 0
LPOS {p}l b COUNT 1 COUNT 2
LPOS {p}l b rank 1 count 1 maxlen 6
LPOS {p}l a RANK 3 COUNT 1
");
            P(cases, "T-LST-48", "LPOS argument errors", @"
RPUSH {p}l a b
LPOS {p}l a RANK 0
LPOS {p}l a RANK -9223372036854775808
LPOS {p}l a COUNT -1
LPOS {p}l a MAXLEN -1
LPOS {p}l a RANK x
LPOS {p}l a FOO 1
LPOS {p}l a RANK
LPOS {p}l
");
        }

        private static void AddEdits(List<TestCaseDescriptor> cases)
        {
            P(cases, "T-LST-49", "LMOVE LEFT RIGHT", @"
RPUSH {p}a 1 2 3
RPUSH {p}b x
LMOVE {p}a {p}b LEFT RIGHT
LRANGE {p}a 0 -1
LRANGE {p}b 0 -1
LMOVE {p}a {p}new LEFT RIGHT
LRANGE {p}new 0 -1
");
            P(cases, "T-LST-50", "LMOVE RIGHT LEFT", @"
RPUSH {p}a 1 2 3
RPUSH {p}b x
LMOVE {p}a {p}b RIGHT LEFT
LRANGE {p}a 0 -1
LRANGE {p}b 0 -1
");
            P(cases, "T-LST-51", "LMOVE LEFT LEFT and RIGHT RIGHT", @"
RPUSH {p}a 1 2 3
RPUSH {p}b x
LMOVE {p}a {p}b LEFT LEFT
LMOVE {p}a {p}b RIGHT RIGHT
LRANGE {p}a 0 -1
LRANGE {p}b 0 -1
");
            P(cases, "T-LST-52", "LMOVE from a missing key and emptying the source", @"
LMOVE {p}missing {p}b LEFT RIGHT
EXISTS {p}b
RPUSH {p}a only
LMOVE {p}a {p}b right left
EXISTS {p}a
LRANGE {p}b 0 -1
LMOVE {p}a {p}b UP DOWN
LMOVE {p}a {p}b LEFT
");
            P(cases, "T-LST-53", "LMOVE rotation on one key", @"
RPUSH {p}r a b c d
LMOVE {p}r {p}r LEFT RIGHT
LRANGE {p}r 0 -1
LMOVE {p}r {p}r RIGHT LEFT
LMOVE {p}r {p}r RIGHT LEFT
LRANGE {p}r 0 -1
LMOVE {p}r {p}r LEFT LEFT
LRANGE {p}r 0 -1
RPUSH {p}one x
LMOVE {p}one {p}one RIGHT RIGHT
LRANGE {p}one 0 -1
");
            P(cases, "T-LST-54", "RPOPLPUSH", @"
RPUSH {p}a 1 2 3
RPOPLPUSH {p}a {p}b
RPOPLPUSH {p}a {p}b
LRANGE {p}a 0 -1
LRANGE {p}b 0 -1
RPOPLPUSH {p}b {p}b
LRANGE {p}b 0 -1
RPOPLPUSH {p}missing {p}b
RPOPLPUSH {p}a
");
            P(cases, "T-LST-55", "LMPOP takes from the first non-empty list", @"
RPUSH {p}b 1 2 3
LMPOP 2 {p}a {p}b LEFT
LMPOP 2 {p}a {p}b RIGHT
RPUSH {p}a x
LMPOP 2 {p}a {p}b RIGHT
LMPOP 3 {p}a {p}c {p}d LEFT
EXISTS {p}a
");
            P(cases, "T-LST-56", "LMPOP COUNT", @"
RPUSH {p}a 1 2 3 4 5
LMPOP 1 {p}a LEFT COUNT 2
LMPOP 1 {p}a RIGHT COUNT 2
LMPOP 1 {p}a RIGHT COUNT 10
EXISTS {p}a
LMPOP 1 {p}a LEFT COUNT 1
");
            P(cases, "T-LST-57", "LMPOP argument errors", @"
RPUSH {p}a 1
LMPOP 0 {p}a LEFT
LMPOP -1 {p}a LEFT
LMPOP x {p}a LEFT
LMPOP 2 {p}a LEFT
LMPOP 1 {p}a UP
LMPOP 1 {p}a LEFT COUNT 0
LMPOP 1 {p}a LEFT COUNT -1
LMPOP 1 {p}a LEFT COUNT x
LMPOP 1 {p}a LEFT COUNT 1 COUNT 2
LMPOP 1 {p}a LEFT FOO
LMPOP 1 {p}a
LLEN {p}a
");
        }

        private static void AddWrongType(List<TestCaseDescriptor> cases)
        {
            const string setup = @"
SET {p}s v
HSET {p}h f v
SADD {p}t a
ZADD {p}z 1 a
XADD {p}x 1-1 f v
";
            const string check = @"
GET {p}s
HGETALL {p}h
SMEMBERS {p}t
ZRANGE {p}z 0 -1 WITHSCORES
XLEN {p}x
";
            string[][] groups = new string[][]
            {
                new string[] { "LPUSH {k} a", "RPUSH {k} a", "LPUSHX {k} a", "RPUSHX {k} a", "LPOP {k}", "RPOP {k}", "LPOP {k} 2", "RPOP {k} 0" },
                new string[] { "LLEN {k}", "LRANGE {k} 0 -1", "LINDEX {k} 0", "LSET {k} 0 a", "LPOS {k} a", "LPOS {k} a COUNT 0" },
                new string[] { "LINSERT {k} BEFORE a b", "LREM {k} 0 a", "LTRIM {k} 0 1" },
                new string[] { "LMOVE {k} {p}dst LEFT RIGHT", "LMOVE {p}src {k} LEFT RIGHT", "RPOPLPUSH {k} {p}dst", "RPOPLPUSH {p}src {k}", "LMPOP 1 {k} LEFT", "LMPOP 2 {p}none {k} RIGHT COUNT 2", "LMOVEM {k} {p}dst LEFT RIGHT" }
            };
            for (int g = 0; g < groups.Length; g++)
            {
                StringBuilder sb = new StringBuilder(setup);
                sb.Append("RPUSH {p}src a b\n");
                List<string> names = new List<string>();
                foreach (string command in groups[g])
                {
                    string name = command.Substring(0, command.IndexOf(' '));
                    if (!names.Contains(name)) names.Add(name);
                    foreach (string key in new string[] { "{p}s", "{p}h", "{p}t", "{p}z", "{p}x" })
                    {
                        sb.Append(command.Replace("{k}", key)).Append('\n');
                    }
                }
                sb.Append(check);
                sb.Append("LRANGE {p}src 0 -1\nEXISTS {p}dst\n");
                string id = "T-LST-" + (58 + g).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                P(cases, id, "WRONGTYPE: " + String.Join(", ", names) + " against a string, hash, set, sorted set, and stream", sb.ToString());
            }
        }

        private static void AddTargetCases(List<TestCaseDescriptor> cases, TestTargetEnum target)
        {
            cases.Add(RespCollectionCases.Resp(SuiteId, "T-LST-62", "T-LST-62: A 1,000,000-element list at both ends within budget (pushes of 500; end operations within 5 s)", async (px, p, ct) =>
            {
                string key = p + "big";
                const int total = 1000000;
                const int batch = 500;
                Stopwatch load = Stopwatch.StartNew();
                for (int start = 0; start < total; start += batch)
                {
                    List<string> args = new List<string>(2 + batch) { "RPUSH", key };
                    for (int i = start; i < start + batch; i++) args.Add(RespCollectionCases.S(i));
                    Check.Equal(":" + RespCollectionCases.S(start + batch) + "\r\n", await px.CommandAsync(args.ToArray()), "batch from " + start);
                }
                Check.True(load.Elapsed < TimeSpan.FromSeconds(180), "load within 180 s: " + load.Elapsed);
                Stopwatch sw = Stopwatch.StartNew();
                Check.Equal(":1000000\r\n", await px.CommandAsync("LLEN", key), "LLEN");
                Check.Equal(":1000001\r\n", await px.CommandAsync("LPUSH", key, "head"), "LPUSH at the head");
                Check.Equal(":1000002\r\n", await px.CommandAsync("RPUSH", key, "tail"), "RPUSH at the tail");
                Check.Equal("$4\r\nhead\r\n", await px.CommandAsync("LINDEX", key, "0"), "LINDEX 0");
                Check.Equal("$4\r\ntail\r\n", await px.CommandAsync("LINDEX", key, "-1"), "LINDEX -1");
                Check.Equal("$6\r\n499999\r\n", await px.CommandAsync("LINDEX", key, "500000"), "LINDEX middle");
                Check.Equal("$4\r\nhead\r\n", await px.CommandAsync("LPOP", key), "LPOP");
                Check.Equal("$4\r\ntail\r\n", await px.CommandAsync("RPOP", key), "RPOP");
                Check.Equal("*2\r\n$1\r\n0\r\n$1\r\n1\r\n", await px.CommandAsync("LRANGE", key, "0", "1"), "LRANGE head");
                Check.Equal("*2\r\n$6\r\n999998\r\n$6\r\n999999\r\n", await px.CommandAsync("LRANGE", key, "-2", "-1"), "LRANGE tail");
                Check.Equal("+OK\r\n", await px.CommandAsync("LSET", key, "-1", "last"), "LSET tail");
                Check.Equal("$1\r\n0\r\n", await px.CommandAsync("LMOVE", key, key, "LEFT", "RIGHT"), "LMOVE rotation takes the head");
                Check.Equal("*2\r\n$4\r\nlast\r\n$1\r\n0\r\n", await px.CommandAsync("LRANGE", key, "-2", "-1"), "rotated to the tail");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), "end operations within 5 s: " + sw.Elapsed);
                sw.Restart();
                Check.Equal(":1\r\n", await px.CommandAsync("DEL", key), "DEL");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(30), "DEL within 30 s: " + sw.Elapsed);
            }));

            if (target == TestTargetEnum.Memory)
            {
                cases.Add(RespCollectionCases.Resp(SuiteId, "T-LST-63", "T-LST-63: The Memory deque stays correct as its ring wraps around (5,000 seeded operations against a model)", async (px, p, ct) =>
                {
                    string key = p + "dq";
                    List<string> model = new List<string>();
                    Random random = new Random(20261206);
                    for (int step = 0; step < 5000; step++)
                    {
                        int op = random.Next(10);
                        string v = "v" + RespCollectionCases.S(step);
                        if (op < 3)
                        {
                            await px.CommandAsync("RPUSH", key, v);
                            model.Add(v);
                        }
                        else if (op < 6)
                        {
                            await px.CommandAsync("LPUSH", key, v);
                            model.Insert(0, v);
                        }
                        else if (op == 6 && model.Count > 0)
                        {
                            Check.Equal(model[0], RespCollectionCases.Bulk(await px.CommandAsync("LPOP", key)), "LPOP at " + step);
                            model.RemoveAt(0);
                        }
                        else if (op == 7 && model.Count > 0)
                        {
                            Check.Equal(model[model.Count - 1], RespCollectionCases.Bulk(await px.CommandAsync("RPOP", key)), "RPOP at " + step);
                            model.RemoveAt(model.Count - 1);
                        }
                        else if (op == 8 && model.Count > 2)
                        {
                            int index = random.Next(model.Count);
                            string pivot = model[index];
                            Check.Equal(":" + RespCollectionCases.S(model.Count + 1) + "\r\n", await px.CommandAsync("LINSERT", key, "AFTER", pivot, v), "LINSERT at " + step);
                            model.Insert(model.IndexOf(pivot) + 1, v);
                        }
                        else if (op == 9 && model.Count > 2)
                        {
                            int index = random.Next(model.Count);
                            string removed = model[index];
                            Check.Equal(":1\r\n", await px.CommandAsync("LREM", key, "1", removed), "LREM at " + step);
                            model.RemoveAt(index);
                        }
                        if (step % 97 == 0 && model.Count > 0)
                        {
                            Check.Equal(String.Join(",", model), String.Join(",", RespCollectionCases.Bulks(await px.CommandAsync("LRANGE", key, "0", "-1"))), "LRANGE at " + step);
                            int probe = random.Next(model.Count);
                            Check.Equal(model[probe], RespCollectionCases.Bulk(await px.CommandAsync("LINDEX", key, RespCollectionCases.S(probe - model.Count))), "LINDEX at " + step);
                        }
                    }
                    Check.Equal(":" + RespCollectionCases.S(model.Count) + "\r\n", await px.CommandAsync("LLEN", key), "final LLEN");
                    Check.Equal(String.Join(",", model), String.Join(",", RespCollectionCases.Bulks(await px.CommandAsync("LRANGE", key, "0", "-1"))), "final contents");
                }));
            }
            else
            {
                cases.Add(RespCollectionCases.Skip(SuiteId, "T-LST-63", "T-LST-63: The Memory deque stays correct as its ring wraps around", "Memory only: the deque is the Memory engine's list representation"));
            }

            cases.Add(RespCollectionCases.Resp(SuiteId, "T-LST-64", "T-LST-64: 200 connections LPUSH one list (and 16 workers on 2N in Durable)", async (px, p, ct) =>
            {
                List<RawResp> clients = await RespCollectionCases.ConnectManyAsync(200, ct);
                try
                {
                    await RespCollectionCases.ParallelAsync(200, async i =>
                    {
                        for (int j = 0; j < 3; j++) RespCollectionCases.Ok(await RespCollectionCases.SendAsync(clients[i], "LPUSH", p + "q", "w" + RespCollectionCases.S(i) + ":" + RespCollectionCases.S(j)));
                    });
                }
                finally
                {
                    foreach (RawResp c in clients) c.Dispose();
                }
                Check.Equal(":600\r\n", await px.CommandAsync("LLEN", p + "q"), "every push landed");
                List<string> all = RespCollectionCases.Bulks(await px.CommandAsync("LRANGE", p + "q", "0", "-1"));
                Check.Equal(600, new HashSet<string>(all, StringComparer.Ordinal).Count, "every element once");
                Dictionary<string, int> last = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int k = all.Count - 1; k >= 0; k--)
                {
                    string[] parts = all[k].Split(':');
                    int j = Int32.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                    int previous;
                    if (last.TryGetValue(parts[0], out previous)) Check.True(j > previous, "per-connection order kept for " + parts[0]);
                    last[parts[0]] = j;
                }

                if (TestTarget.Current == TestTargetEnum.Durable)
                {
                    await RespCollectionCases.TwoNodesAsync(async (run, token) =>
                    {
                        await RespCollectionCases.ParallelAsync(16, async i =>
                        {
                            for (int j = 0; j < 25; j++) RespCollectionCases.Ok(await run(i, new string[] { "LPUSH", "q", "w" + RespCollectionCases.S(i) + ":" + RespCollectionCases.S(j) }));
                        });
                        Check.Equal(":400\r\n", await run(1, new string[] { "LLEN", "q" }), "2N pushes landed");
                        List<string> both = RespCollectionCases.Bulks(await run(0, new string[] { "LRANGE", "q", "0", "-1" }));
                        Check.Equal(400, new HashSet<string>(both, StringComparer.Ordinal).Count, "2N elements once");
                    }, ct);
                }
            }));

            cases.Add(RespCollectionCases.Resp(SuiteId, "T-LST-65", "T-LST-65: LMOVE under contention keeps every element exactly once (and 2N in Durable)", async (px, p, ct) =>
            {
                List<string> init = new List<string> { "RPUSH", p + "a" };
                for (int i = 0; i < 20; i++) init.Add("e" + RespCollectionCases.S(i));
                await px.CommandAsync(init.ToArray());
                List<RawResp> clients = await RespCollectionCases.ConnectManyAsync(50, ct);
                try
                {
                    await RespCollectionCases.ParallelAsync(50, async i =>
                    {
                        for (int j = 0; j < 20; j++)
                        {
                            bool forward = (i + j) % 2 == 0;
                            string r = await RespCollectionCases.SendAsync(clients[i], "LMOVE", forward ? p + "a" : p + "b", forward ? p + "b" : p + "a", j % 3 == 0 ? "LEFT" : "RIGHT", j % 4 == 0 ? "LEFT" : "RIGHT");
                            RespCollectionCases.Ok(r);
                            RespCollectionCases.Ok(await RespCollectionCases.SendAsync(clients[i], "LMOVE", p + "a", p + "a", "LEFT", "RIGHT"));
                        }
                    });
                }
                finally
                {
                    foreach (RawResp c in clients) c.Dispose();
                }
                List<string> all = RespCollectionCases.Bulks(await px.CommandAsync("LRANGE", p + "a", "0", "-1"));
                all.AddRange(RespCollectionCases.Bulks(await px.CommandAsync("LRANGE", p + "b", "0", "-1")));
                Check.Equal(20, all.Count, "no element lost or duplicated");
                Check.Equal(20, new HashSet<string>(all, StringComparer.Ordinal).Count, "distinct");

                if (TestTarget.Current == TestTargetEnum.Durable)
                {
                    await RespCollectionCases.TwoNodesAsync(async (run, token) =>
                    {
                        List<string> seed = new List<string> { "RPUSH", "a" };
                        for (int i = 0; i < 20; i++) seed.Add("e" + RespCollectionCases.S(i));
                        RespCollectionCases.Ok(await run(0, seed.ToArray()));
                        await RespCollectionCases.ParallelAsync(16, async i =>
                        {
                            for (int j = 0; j < 10; j++)
                            {
                                bool forward = (i + j) % 2 == 0;
                                RespCollectionCases.Ok(await run(i, new string[] { "LMOVE", forward ? "a" : "b", forward ? "b" : "a", "LEFT", "RIGHT" }));
                            }
                        });
                        List<string> both = RespCollectionCases.Bulks(await run(0, new string[] { "LRANGE", "a", "0", "-1" }));
                        both.AddRange(RespCollectionCases.Bulks(await run(1, new string[] { "LRANGE", "b", "0", "-1" })));
                        Check.Equal(20, both.Count, "2N: no element lost or duplicated");
                        Check.Equal(20, new HashSet<string>(both, StringComparer.Ordinal).Count, "2N: distinct");
                    }, ct);
                }
            }));

            cases.Add(RespCollectionCases.Engine(SuiteId, "T-LST-66", "T-LST-66: List writes publish Modified with the Redis event name and the emptied list publishes Deleted (keyspace delivery is M12)", async (engine, context, stack, ct) =>
            {
                using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                {
                    string[][] steps = new string[][]
                    {
                        new string[] { "lpush", "LPUSH", "l", "a", "b" },
                        new string[] { "rpush", "RPUSH", "l", "c", "d" },
                        new string[] { "lpush", "LPUSHX", "l", "e" },
                        new string[] { "rpush", "RPUSHX", "l", "f" },
                        new string[] { "lset", "LSET", "l", "0", "x" },
                        new string[] { "linsert", "LINSERT", "l", "BEFORE", "x", "y" },
                        new string[] { "lrem", "LREM", "l", "1", "y" },
                        new string[] { "ltrim", "LTRIM", "l", "0", "4" },
                        new string[] { "lpop", "LPOP", "l" },
                        new string[] { "rpop", "RPOP", "l" },
                        new string[] { "lpop", "LMOVE", "l", "m", "LEFT", "RIGHT" },
                        new string[] { "rpop", "RPOPLPUSH", "l", "m" },
                        new string[] { "lpop", "LMOVE", "l", "m", "LEFT", "LEFT" }
                    };
                    foreach (string[] step in steps)
                    {
                        string[] args = new string[step.Length - 1];
                        Array.Copy(step, 1, args, 0, args.Length);
                        RespCollectionCases.Ok(await EngineScript.ExecuteAsync(engine, context, args, ct));
                        ObjectEvent? evt = await RespCollectionCases.NextAsync(sub, ObjectEventTypeEnum.Modified, step[0]);
                        Check.NotNull(evt, "Modified " + step[0] + " after " + step[1]);
                    }
                    Check.Equal(":0\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "LPUSHX", "nosuch", "a" }, ct), "LPUSHX on a missing key");
                    Check.Equal(":0\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "LLEN", "l" }, ct), "l emptied by the moves");
                    ObjectEvent? deleted = await RespCollectionCases.NextAsync(sub, ObjectEventTypeEnum.Deleted, null);
                    Check.NotNull(deleted, "Deleted when the source list empties");
                    Check.Equal("l", deleted!.Key, "deleted key");
                    RespCollectionCases.Ok(await EngineScript.ExecuteAsync(engine, context, new string[] { "LMPOP", "1", "m", "LEFT", "COUNT", "10" }, ct));
                    ObjectEvent? lmpop = await RespCollectionCases.NextAsync(sub, ObjectEventTypeEnum.Modified, "lpop");
                    Check.NotNull(lmpop, "Modified lpop after LMPOP LEFT");
                }
            }));
        }

        private static void AddBlocks(List<TestCaseDescriptor> cases)
        {
            P(cases, "T-LST-67", "Parity block: a work queue", @"
LPUSH {p}jobs j1 j2 j3
RPOPLPUSH {p}jobs {p}processing
LRANGE {p}processing 0 -1
LREM {p}processing 1 j1
LMOVE {p}jobs {p}processing RIGHT LEFT
LLEN {p}jobs
LLEN {p}processing
LMPOP 2 {p}processing {p}jobs RIGHT COUNT 5
LMPOP 2 {p}processing {p}jobs RIGHT COUNT 5
EXISTS {p}jobs {p}processing
");
            P(cases, "T-LST-68", "Parity block: a capped log", @"
LPUSH {p}log e1
LPUSH {p}log e2
LPUSH {p}log e3
LPUSH {p}log e4
LTRIM {p}log 0 2
LRANGE {p}log 0 -1
LPUSH {p}log e5
LTRIM {p}log 0 2
LRANGE {p}log 0 -1
LINDEX {p}log -1
LPOS {p}log e3
");
            P(cases, "T-LST-69", "Parity block: editing in the middle", @"
RPUSH {p}m a b c d e
LINSERT {p}m AFTER c c2
LINSERT {p}m BEFORE a a0
LSET {p}m 3 B
LREM {p}m 0 c2
LRANGE {p}m 0 -1
LPOS {p}m B
LINDEX {p}m 3
LTRIM {p}m 1 -2
LRANGE {p}m 0 -1
LLEN {p}m
");
            P(cases, "T-LST-70", "Parity block: duplicates", @"
RPUSH {p}d x y x y x
LPOS {p}d x COUNT 0
LPOS {p}d y RANK -1
LREM {p}d -1 x
LRANGE {p}d 0 -1
LINSERT {p}d BEFORE x z
LRANGE {p}d 0 -1
LREM {p}d 0 x
LRANGE {p}d 0 -1
");
            P(cases, "T-LST-71", "Parity block: LMOVEM", @"
RPUSH {p}a 1 2 3 4 5
LMOVEM {p}a {p}b LEFT RIGHT
LMOVEM {p}a {p}b LEFT RIGHT COUNT 2 OBO
LMOVEM {p}a {p}b RIGHT LEFT COUNT 2 BULK
LRANGE {p}a 0 -1
LRANGE {p}b 0 -1
LMOVEM {p}b {p}a RIGHT LEFT EXACTLY 9 BULK
LMOVEM {p}b {p}a RIGHT LEFT EXACTLY 5 OBO
LRANGE {p}a 0 -1
EXISTS {p}b
LMOVEM {p}a {p}a LEFT RIGHT COUNT 2 OBO
LRANGE {p}a 0 -1
LMOVEM {p}missing {p}a LEFT RIGHT
LMOVEM {p}a {p}b LEFT RIGHT COUNT 1
LMOVEM {p}a {p}b LEFT RIGHT 1
");
            P(cases, "T-LST-72", "Parity block: a stack and a ring", @"
RPUSH {p}s 1
RPUSH {p}s 2
RPUSH {p}s 3
RPOP {p}s
RPUSH {p}s 4
RPOP {p}s 2
RPUSH {p}ring a b c
RPOPLPUSH {p}ring {p}ring
RPOPLPUSH {p}ring {p}ring
LRANGE {p}ring 0 -1
LMOVE {p}ring {p}s LEFT RIGHT
LRANGE {p}s 0 -1
EXPIRE {p}s 100
@near=1 TTL {p}s
LPUSH {p}s 0
@near=1 TTL {p}s
");
            P(cases, "T-LST-73", "Parity block: growth past the small encoding", @"
RPUSH {p}g a
OBJECT ENCODING {p}g
RPUSH {p}g 0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789
LLEN {p}g
LINDEX {p}g 1
LPOP {p}g
RPOP {p}g
EXISTS {p}g
");
        }

        private static void AddRenumbering(List<TestCaseDescriptor> cases, TestTargetEnum target)
        {
            if (target != TestTargetEnum.Durable || !PostgresTestFixture.IsAvailable())
            {
                string reason = target != TestTargetEnum.Durable ? "Durable only: sparse list positions are the Durable engine's representation" : "PostgreSQL test database unavailable";
                cases.Add(RespCollectionCases.Skip(SuiteId, "T-LST-74", "T-LST-74: Durable renumbering under concurrent LINSERT at one pivot (2N)", reason));
                cases.Add(RespCollectionCases.Skip(SuiteId, "T-LST-75", "T-LST-75: Durable renumbering under concurrent LINSERT while both ends grow (2N)", reason));
                return;
            }

            cases.Add(new TestCaseDescriptor(SuiteId, "T-LST-74", "T-LST-74: Durable renumbering under concurrent LINSERT at one pivot (2N)", async ct =>
            {
                await RespCollectionCases.TwoNodesAsync(async (run, token) =>
                {
                    RespCollectionCases.Ok(await run(0, new string[] { "RPUSH", "l", "head", "pivot", "tail" }));
                    // Every insert lands just before the pivot, halving one gap each time, so the gap of 2^20 runs out
                    // after about 20 inserts and the list renumbers many times.
                    await RespCollectionCases.ParallelAsync(16, async i =>
                    {
                        for (int j = 0; j < 12; j++)
                        {
                            string r = await run(i, new string[] { "LINSERT", "l", "BEFORE", "pivot", "w" + RespCollectionCases.S(i) + ":" + RespCollectionCases.S(j) });
                            Check.True(r.StartsWith(":", StringComparison.Ordinal) && r != ":-1\r\n", "LINSERT reply " + r);
                        }
                    });
                    List<string> all = RespCollectionCases.Bulks(await run(1, new string[] { "LRANGE", "l", "0", "-1" }));
                    Check.Equal(3 + 16 * 12, all.Count, "every insert kept");
                    Check.Equal("head", all[0], "head first");
                    Check.Equal("pivot", all[all.Count - 2], "pivot after every insert");
                    Check.Equal("tail", all[all.Count - 1], "tail last");
                    Check.Equal(all.Count, new HashSet<string>(all, StringComparer.Ordinal).Count, "distinct");
                    Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int k = 1; k < all.Count - 2; k++)
                    {
                        string[] parts = all[k].Split(':');
                        int j = Int32.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                        int previous;
                        if (seen.TryGetValue(parts[0], out previous)) Check.True(j > previous, "a worker's inserts stay in insertion order: " + all[k]);
                        seen[parts[0]] = j;
                    }
                    for (int k = 0; k < all.Count; k++)
                    {
                        Check.Equal(all[k], RespCollectionCases.Bulk(await run(k, new string[] { "LINDEX", "l", RespCollectionCases.S(k) })), "LINDEX " + k + " agrees with LRANGE on both nodes");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-LST-75", "T-LST-75: Durable renumbering under concurrent LINSERT while both ends grow (2N)", async ct =>
            {
                await RespCollectionCases.TwoNodesAsync(async (run, token) =>
                {
                    RespCollectionCases.Ok(await run(0, new string[] { "RPUSH", "l", "p" }));
                    await RespCollectionCases.ParallelAsync(16, async i =>
                    {
                        for (int j = 0; j < 10; j++)
                        {
                            string v = "w" + RespCollectionCases.S(i) + ":" + RespCollectionCases.S(j);
                            if (i % 4 == 0) RespCollectionCases.Ok(await run(i, new string[] { "LPUSH", "l", v }));
                            else if (i % 4 == 1) RespCollectionCases.Ok(await run(i, new string[] { "RPUSH", "l", v }));
                            else if (i % 4 == 2) RespCollectionCases.Ok(await run(i, new string[] { "LINSERT", "l", "AFTER", "p", v }));
                            else RespCollectionCases.Ok(await run(i, new string[] { "LINSERT", "l", "BEFORE", "p", v }));
                        }
                    });
                    List<string> all = RespCollectionCases.Bulks(await run(1, new string[] { "LRANGE", "l", "0", "-1" }));
                    Check.Equal(1 + 160, all.Count, "every element kept");
                    int pivot = all.IndexOf("p");
                    Dictionary<string, int> order = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int k = 0; k < all.Count; k++) order[all[k]] = k;
                    for (int i = 0; i < 16; i++)
                    {
                        for (int j = 1; j < 10; j++)
                        {
                            int before = order["w" + RespCollectionCases.S(i) + ":" + RespCollectionCases.S(j - 1)];
                            int after = order["w" + RespCollectionCases.S(i) + ":" + RespCollectionCases.S(j)];
                            if (i % 4 == 0) Check.True(after < before && after < pivot, "LPUSH order for worker " + i);
                            else if (i % 4 == 1) Check.True(after > before && after > pivot, "RPUSH order for worker " + i);
                            else if (i % 4 == 2) Check.True(after < before && after > pivot, "LINSERT AFTER order for worker " + i);
                            else Check.True(after > before && after < pivot, "LINSERT BEFORE order for worker " + i);
                        }
                    }
                    Check.Equal(String.Join(",", all), String.Join(",", RespCollectionCases.Bulks(await run(0, new string[] { "LRANGE", "l", "0", "-1" }))), "both nodes read the same order");
                }, ct);
            }));
        }
    }
}
