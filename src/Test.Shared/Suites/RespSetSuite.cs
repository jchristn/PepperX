namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using Touchstone.Core;

    /// <summary>
    /// T-SETD: the set family over RESP (per target). Parity scripts run against the pinned Redis and the current
    /// target under RESP2 and RESP3; random replies compare by type and length, hash-ordered replies unordered.
    /// Concurrency cases use two engine nodes on the Durable target and RESP connections on the Memory target.
    /// </summary>
    public static class RespSetSuite
    {
        private const string SuiteId = "RespSets";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-SETD-01 to 42: the commands.
            cases.Add(P("T-SETD-01", "SADD counts new members only", @"
SADD {p}s a b c
SADD {p}s a b d
SADD {p}s a a a
SADD {p}s e e f
SCARD {p}s
"));
            cases.Add(P("T-SETD-02", "SADD creates the key and checks arity", @"
EXISTS {p}s
SADD {p}s x
TYPE {p}s
SADD {p}s
SADD
"));
            cases.Add(P("T-SETD-03", "SREM counts removed members and deletes the key with the last one", @"
SADD {p}s a b c d
SREM {p}s a x
SREM {p}s b b c
SREM {p}missing a
SREM {p}s d
EXISTS {p}s
SREM {p}s
"));
            cases.Add(P("T-SETD-04", "SMEMBERS in RESP2 and RESP3", @"
SADD {p}s c a b
@unordered SMEMBERS {p}s
SADD {p}i 3 1 2 10
SMEMBERS {p}i
SMEMBERS {p}s extra
"));
            cases.Add(P("T-SETD-05", "SMEMBERS on a missing key", @"
SMEMBERS {p}missing
"));
            cases.Add(P("T-SETD-06", "SISMEMBER", @"
SADD {p}s a 1
SISMEMBER {p}s a
SISMEMBER {p}s 1
SISMEMBER {p}s z
SISMEMBER {p}missing a
SISMEMBER {p}s
"));
            cases.Add(P("T-SETD-07", "SMISMEMBER", @"
SADD {p}s a b
SMISMEMBER {p}s a z b a
SMISMEMBER {p}missing a b
SMISMEMBER {p}s
"));
            cases.Add(P("T-SETD-08", "SCARD", @"
SCARD {p}missing
SADD {p}s a b c
SCARD {p}s
SADD {p}i 1 2 3 4
SCARD {p}i
SCARD {p}s x
"));
            cases.Add(P("T-SETD-09", "SPOP without a count", @"
SADD {p}s only
SPOP {p}s
EXISTS {p}s
SADD {p}t a b c
@type SPOP {p}t
SCARD {p}t
SPOP {p}missing
"));
            cases.Add(P("T-SETD-10", "SPOP with a count", @"
SADD {p}s a b c d e
@len SPOP {p}s 2
SCARD {p}s
SPOP {p}s 0
@len SPOP {p}s 10
EXISTS {p}s
SADD {p}i 1 2 3
@unordered SPOP {p}i 3
EXISTS {p}i
SADD {p}j 1 2 3
@unordered SPOP {p}j 7
"));
            cases.Add(P("T-SETD-11", "SPOP missing key and argument errors", @"
SPOP {p}missing
SPOP {p}missing 3
SPOP {p}missing 0
SPOP {p}missing -1
SPOP {p}missing x
SPOP {p}missing 1 2
SADD {p}s a
SPOP {p}s -1
"));
            cases.Add(Uniformity());
            cases.Add(P("T-SETD-13", "SRANDMEMBER without a count", @"
SADD {p}s only
SRANDMEMBER {p}s
SCARD {p}s
SADD {p}t a b c
@type SRANDMEMBER {p}t
SCARD {p}t
SRANDMEMBER {p}missing
"));
            cases.Add(P("T-SETD-14", "SRANDMEMBER with a positive count returns distinct members", @"
SADD {p}s a b c d e
@len SRANDMEMBER {p}s 3
@unordered SRANDMEMBER {p}s 5
@unordered SRANDMEMBER {p}s 50
SRANDMEMBER {p}s 0
SADD {p}i 1 2 3
@unordered SRANDMEMBER {p}i 3
SCARD {p}s
"));
            cases.Add(P("T-SETD-15", "SRANDMEMBER with a negative count may repeat", @"
SADD {p}s a b c
@len SRANDMEMBER {p}s -5
@len SRANDMEMBER {p}s -1
SADD {p}one x
SRANDMEMBER {p}one -4
SCARD {p}s
"));
            cases.Add(P("T-SETD-16", "SRANDMEMBER on a missing key and argument errors", @"
SRANDMEMBER {p}missing
SRANDMEMBER {p}missing 3
SRANDMEMBER {p}missing -3
SRANDMEMBER {p}missing 0
SRANDMEMBER {p}missing x
SRANDMEMBER {p}missing 1 2
"));
            cases.Add(P("T-SETD-17", "SMOVE moves a member", @"
SADD {p}a x y
SADD {p}b z
SMOVE {p}a {p}b x
@unordered SMEMBERS {p}a
@unordered SMEMBERS {p}b
SMOVE {p}a {p}new y
EXISTS {p}a
SMEMBERS {p}new
"));
            cases.Add(P("T-SETD-18", "SMOVE with a missing member or source", @"
SADD {p}a x
SMOVE {p}a {p}b nothere
EXISTS {p}b
SMOVE {p}missing {p}b x
EXISTS {p}b
SADD {p}b x
SMOVE {p}a {p}b x
SCARD {p}b
EXISTS {p}a
"));
            cases.Add(P("T-SETD-19", "SMOVE to the same key", @"
SADD {p}a x y
SMOVE {p}a {p}a x
SMOVE {p}a {p}a z
@unordered SMEMBERS {p}a
"));
            cases.Add(P("T-SETD-20", "SMOVE with a destination or source of another type", @"
SADD {p}a x
SET {p}str v
SMOVE {p}a {p}str x
SISMEMBER {p}a x
SMOVE {p}str {p}a x
SMOVE {p}a {p}str nothere
SMOVE {p}missing {p}str x
"));
            cases.Add(P("T-SETD-21", "SMOVE of the last member deletes the source", @"
SADD {p}a only
SADD {p}b other
SMOVE {p}a {p}b only
EXISTS {p}a
SCARD {p}b
TYPE {p}a
SMOVE {p}a
"));
            cases.Add(P("T-SETD-22", "SINTER with one key", @"
SADD {p}a x y z
@unordered SINTER {p}a
SINTER {p}missing
SINTER
"));
            cases.Add(P("T-SETD-23", "SINTER with two keys", @"
SADD {p}a 1 2 3 4
SADD {p}b 3 4 5
SINTER {p}a {p}b
SADD {p}c x y
SADD {p}d y z
SINTER {p}c {p}d
SINTER {p}a {p}c
SINTER {p}a {p}missing
SINTER {p}missing {p}a
"));
            cases.Add(P("T-SETD-24", "SINTER with five keys", @"
SADD {p}a a b c d e
SADD {p}b b c d e f
SADD {p}c c d e f g
SADD {p}d d e f g h
SADD {p}e e d x
@unordered SINTER {p}a {p}b {p}c {p}d {p}e
SINTER {p}a {p}b {p}c {p}d {p}missing
SINTER {p}a {p}a {p}a {p}a {p}a
"));
            cases.Add(P("T-SETD-25", "SUNION with one key", @"
SADD {p}a x y
@unordered SUNION {p}a
SUNION {p}missing
"));
            cases.Add(P("T-SETD-26", "SUNION with two keys", @"
SADD {p}a 1 2 3
SADD {p}b 3 4
SUNION {p}a {p}b
SADD {p}c x
@unordered SUNION {p}a {p}c
@unordered SUNION {p}missing {p}c
"));
            cases.Add(P("T-SETD-27", "SUNION with five keys", @"
SADD {p}a a b
SADD {p}b b c
SADD {p}c c d
SADD {p}d d e
@unordered SUNION {p}a {p}b {p}c {p}d {p}missing
SADD {p}e 1
@unordered SUNION {p}a {p}b {p}c {p}d {p}e
"));
            cases.Add(P("T-SETD-28", "SDIFF with one key", @"
SADD {p}a x y
@unordered SDIFF {p}a
SDIFF {p}missing
"));
            cases.Add(P("T-SETD-29", "SDIFF with two keys", @"
SADD {p}a 1 2 3 4
SADD {p}b 3 4 5
SDIFF {p}a {p}b
SDIFF {p}b {p}a
@unordered SDIFF {p}a {p}missing
SDIFF {p}missing {p}a
SADD {p}c x y z
SADD {p}d y
@unordered SDIFF {p}c {p}d
"));
            cases.Add(P("T-SETD-30", "SDIFF with five keys", @"
SADD {p}a a b c d e f
SADD {p}b a
SADD {p}c b
SADD {p}d c
SADD {p}e d
@unordered SDIFF {p}a {p}b {p}c {p}d {p}e
SDIFF {p}a {p}b {p}c {p}d {p}a
@unordered SDIFF {p}a {p}missing {p}b {p}missing {p}c
"));
            cases.Add(P("T-SETD-31", "SINTERSTORE overwrites a key of any type", @"
SADD {p}a 1 2 3
SADD {p}b 2 3 4
SET {p}d string
SINTERSTORE {p}d {p}a {p}b
TYPE {p}d
SMEMBERS {p}d
RPUSH {p}l x
SINTERSTORE {p}l {p}a
TYPE {p}l
ZADD {p}z 1 m
SINTERSTORE {p}z {p}a {p}b
TYPE {p}z
"));
            cases.Add(P("T-SETD-32", "SUNIONSTORE overwrites a key of any type", @"
SADD {p}a 1 2
SADD {p}b 3
HSET {p}d f v
SUNIONSTORE {p}d {p}a {p}b
TYPE {p}d
SMEMBERS {p}d
SET {p}e x EX 100
SUNIONSTORE {p}e {p}a
TTL {p}e
SCARD {p}e
"));
            cases.Add(P("T-SETD-33", "SDIFFSTORE overwrites a key of any type", @"
SADD {p}a x y z
SADD {p}b y
XADD {p}d 1-1 f v
SDIFFSTORE {p}d {p}a {p}b
TYPE {p}d
@unordered SMEMBERS {p}d
SADD {p}e old
SDIFFSTORE {p}e {p}a
SCARD {p}e
"));
            cases.Add(P("T-SETD-34", "Store variants delete the destination on an empty result", @"
SADD {p}a 1 2
SADD {p}b 3 4
SET {p}d x
SINTERSTORE {p}d {p}a {p}b
EXISTS {p}d
SADD {p}e x
SDIFFSTORE {p}e {p}a {p}a
EXISTS {p}e
SADD {p}f x
SUNIONSTORE {p}f {p}missing {p}missing2
EXISTS {p}f
SET {p}g x
SINTERSTORE {p}g {p}missing
EXISTS {p}g
"));
            cases.Add(P("T-SETD-35", "Store variants with the destination among the sources", @"
SADD {p}a 1 2 3
SADD {p}b 2 3 4
SINTERSTORE {p}a {p}a {p}b
SMEMBERS {p}a
SUNIONSTORE {p}b {p}b {p}a
SMEMBERS {p}b
SDIFFSTORE {p}b {p}b {p}a
SMEMBERS {p}b
SINTERSTORE {p}x
SUNIONSTORE {p}x
"));
            cases.Add(P("T-SETD-36", "SINTERCARD", @"
SADD {p}a 1 2 3 4
SADD {p}b 2 3 4 5
SADD {p}c x
SINTERCARD 1 {p}a
SINTERCARD 2 {p}a {p}b
SINTERCARD 2 {p}a {p}c
SINTERCARD 2 {p}a {p}missing
SINTERCARD 3 {p}a {p}b {p}a
"));
            cases.Add(P("T-SETD-37", "SINTERCARD with LIMIT", @"
SADD {p}a 1 2 3 4
SADD {p}b 2 3 4 5
SINTERCARD 2 {p}a {p}b LIMIT 0
SINTERCARD 2 {p}a {p}b LIMIT 1
SINTERCARD 2 {p}a {p}b LIMIT 2
SINTERCARD 2 {p}a {p}b LIMIT 100
SINTERCARD 2 {p}a {p}b limit 2
"));
            cases.Add(P("T-SETD-38", "SINTERCARD argument errors", @"
SADD {p}a 1
SINTERCARD 0 {p}a
SINTERCARD -1 {p}a
SINTERCARD x {p}a
SINTERCARD 3 {p}a {p}a
SINTERCARD 1 {p}a LIMIT -1
SINTERCARD 1 {p}a LIMIT x
SINTERCARD 1 {p}a LIMIT
SINTERCARD 1 {p}a FOO 1
SINTERCARD 1
"));
            cases.Add(P("T-SETD-39", "SSCAN over a small set returns everything in one call", @"
SADD {p}s a
SSCAN {p}s 0
SADD {p}i 30 1 -2 3
SSCAN {p}i 0
SSCAN {p}i 0 COUNT 1
SSCAN {p}missing 0
"));
            cases.Add(P("T-SETD-40", "SSCAN with MATCH", @"
SADD {p}s foo1 bar1 bar2 f
SSCAN {p}s 0 MATCH foo*
SSCAN {p}s 0 MATCH *2
SSCAN {p}s 0 MATCH zzz*
SSCAN {p}s 0 MATCH f COUNT 100
SADD {p}i 10 11 20 -1 1
SSCAN {p}i 0 MATCH 1*
SSCAN {p}i 0 MATCH *1 COUNT 2
SSCAN {p}i 0 MATCH [^1]*
"));
            cases.Add(ScanCoverage());
            cases.Add(P("T-SETD-42", "SSCAN argument errors and invalid cursors", @"
SADD {p}s a
SSCAN {p}s x
SSCAN {p}s -1
SSCAN {p}s 0 COUNT 0
SSCAN {p}s 0 COUNT -1
SSCAN {p}s 0 COUNT x
SSCAN {p}s 0 MATCH
SSCAN {p}s 0 FOO bar
SSCAN {p}s 0 NOVALUES
SSCAN {p}missing 18446744073709551615
SSCAN {p}s
"));

            cases.Add(P("T-SETD-43", "intset converts to listpack and hashtable at Redis's thresholds", IntsetScript()));
            cases.Add(ConcurrentAdd());
            cases.Add(StoreDeadlock());
            cases.Add(BinaryMembers());
            cases.Add(Events());
            cases.Add(P("T-SETD-WRONGTYPE", "Every set command against a key of another type", WrongTypeScript()));

            // T-SETD-48 to 60: parity script blocks.
            cases.Add(P("T-SETD-48", "Block: tags index", @"
SADD {p}tag:red a1 a2 a3 a4
SADD {p}tag:big a2 a4 a6
SADD {p}tag:new a4 a5 a6 a7
@unordered SINTER {p}tag:red {p}tag:big
@unordered SUNION {p}tag:red {p}tag:new
@unordered SDIFF {p}tag:new {p}tag:big
SINTERCARD 3 {p}tag:red {p}tag:big {p}tag:new
SINTERSTORE {p}out {p}tag:red {p}tag:big {p}tag:new
SMEMBERS {p}out
SREM {p}tag:big a2 a4 a6
EXISTS {p}tag:big
SINTER {p}tag:red {p}tag:big
"));
            cases.Add(P("T-SETD-49", "Block: integer sets stay sorted", @"
SADD {p}n 5 -3 100 0 7 -100 42
SMEMBERS {p}n
SADD {p}n 9223372036854775807 -9223372036854775808
SMEMBERS {p}n
SREM {p}n 0 42
SMEMBERS {p}n
SISMEMBER {p}n 007
SISMEMBER {p}n 7
SADD {p}n 007
SCARD {p}n
OBJECT ENCODING {p}n
"));
            cases.Add(P("T-SETD-50", "Block: moving members between sets", @"
SADD {p}todo t1 t2 t3
SMOVE {p}todo {p}doing t1
SMOVE {p}todo {p}doing t2
SMOVE {p}doing {p}done t1
@unordered SMEMBERS {p}todo
@unordered SMEMBERS {p}doing
SMEMBERS {p}done
SMOVE {p}todo {p}done t3
SMOVE {p}doing {p}done t2
EXISTS {p}todo {p}doing
@unordered SMEMBERS {p}done
SCARD {p}done
"));
            cases.Add(P("T-SETD-51", "Block: store chains", @"
SADD {p}a 1 2 3 4 5 6
SADD {p}b 4 5 6 7 8
SUNIONSTORE {p}u {p}a {p}b
SINTERSTORE {p}i {p}a {p}b
SDIFFSTORE {p}d {p}u {p}i
SMEMBERS {p}d
SDIFFSTORE {p}d {p}d {p}a
SMEMBERS {p}d
SINTERSTORE {p}e {p}d {p}i
EXISTS {p}e
SCARD {p}u
"));
            cases.Add(P("T-SETD-52", "Block: mixed strings and integers", @"
SADD {p}m 1 2 three
OBJECT ENCODING {p}m
@unordered SMEMBERS {p}m
SREM {p}m three
SMEMBERS {p}m
SISMEMBER {p}m 2
SMISMEMBER {p}m 1 2 3 three
"));
            cases.Add(P("T-SETD-53", "Block: SPOP drains a set", @"
SADD {p}s a b c d e f g
@len SPOP {p}s 3
SCARD {p}s
@len SPOP {p}s 3
SCARD {p}s
@type SPOP {p}s
EXISTS {p}s
SPOP {p}s
SPOP {p}s 5
"));
            cases.Add(P("T-SETD-54", "Block: empty strings and long members", @"
SADD {p}s """" a
SISMEMBER {p}s """"
SCARD {p}s
@unordered SMEMBERS {p}s
SADD {p}s xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx
OBJECT ENCODING {p}s
SREM {p}s """"
SCARD {p}s
"));
            cases.Add(P("T-SETD-55", "Block: RESP3 set replies from every reading command", @"
SADD {p}a z
SADD {p}b z
SMEMBERS {p}a
SINTER {p}a {p}b
SUNION {p}a {p}b
SDIFF {p}a {p}b
SPOP {p}a 1
SRANDMEMBER {p}b 1
SRANDMEMBER {p}b -1
SMISMEMBER {p}b z
SSCAN {p}b 0
"));
            cases.Add(P("T-SETD-56", "Block: keys commands on sets", @"
SADD {p}s a b
TYPE {p}s
OBJECT ENCODING {p}s
RENAME {p}s {p}t
EXISTS {p}s
SCARD {p}t
COPY {p}t {p}u
@unordered SMEMBERS {p}u
EXPIRE {p}u 100
@near=1 TTL {p}u
SADD {p}u c
@near=1 TTL {p}u
SREM {p}u a b c
TTL {p}u
DEL {p}t
"));
            cases.Add(P("T-SETD-57", "Block: SUNIONCARD and SDIFFCARD", @"
SADD {p}a 1 2 3
SADD {p}b 3 4
SUNIONCARD 2 {p}a {p}b
SDIFFCARD 2 {p}a {p}b
SUNIONCARD 2 {p}a {p}missing
SDIFFCARD 2 {p}missing {p}a
SUNIONCARD 2 {p}a {p}b LIMIT 2
SUNIONCARD 2 {p}a {p}b APPROX
SUNIONCARD 2 {p}a {p}b approx LIMIT 2
SUNIONCARD 2 {p}a {p}b LIMIT 2 APPROX APPROX
SUNIONCARD 2 {p}a {p}missing APPROX
SUNIONCARD 2 {p}a {p}b APPROX FOO
SDIFFCARD 2 {p}a {p}b APPROX
SINTERCARD 2 {p}a {p}b APPROX
SDIFFCARD 2 {p}a {p}b LIMIT 1
SUNIONCARD 0 {p}a
"));
            cases.Add(P("T-SETD-58", "Block: case-insensitive commands and options", @"
sadd {p}s a b c
scard {p}s
SinterCard 1 {p}s Limit 2
sscan {p}s 0 match a count 10
sismember {p}s a
"));
            cases.Add(P("T-SETD-59", "Block: large sets become hashtable", LargeSetScript()));
            cases.Add(P("T-SETD-60", "Block: one-member edge cases", @"
SADD {p}s 0
SMEMBERS {p}s
SPOP {p}s 1
EXISTS {p}s
SADD {p}s -0
SMEMBERS {p}s
SADD {p}s 0
SCARD {p}s
SADD {p}t 1.0
SISMEMBER {p}t 1
SMEMBERS {p}t
"));

            return new TestSuiteDescriptor(SuiteId, "RESP sets (T-SETD)", cases);
        }

        #region Private-Methods

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RedisParityRunner.Case(SuiteId, id, id + ": " + name, script);
        }

        private static string IntsetScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("SADD {p}i 1 2 3");
            sb.AppendLine("OBJECT ENCODING {p}i");
            for (int start = 4; start <= 512; start += 100)
            {
                sb.Append("SADD {p}i");
                for (int v = start; v < start + 100 && v <= 512; v++) sb.Append(' ').Append(v.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine();
            }
            sb.AppendLine("SCARD {p}i");
            sb.AppendLine("OBJECT ENCODING {p}i");
            sb.AppendLine("SADD {p}i 513");
            sb.AppendLine("OBJECT ENCODING {p}i");
            sb.AppendLine("SADD {p}j 1 2 3");
            sb.AppendLine("SADD {p}j abc");
            sb.AppendLine("OBJECT ENCODING {p}j");
            sb.AppendLine("SADD {p}k 1 2");
            sb.AppendLine("SADD {p}k " + new string('x', 65));
            sb.AppendLine("OBJECT ENCODING {p}k");
            sb.AppendLine("SADD {p}l a");
            for (int start = 0; start < 128; start += 64)
            {
                sb.Append("SADD {p}l");
                for (int v = start; v < start + 64; v++) sb.Append(" m").Append(v.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine();
            }
            sb.AppendLine("SCARD {p}l");
            sb.AppendLine("OBJECT ENCODING {p}l");
            sb.AppendLine("SINTERSTORE {p}s {p}i");
            sb.AppendLine("OBJECT ENCODING {p}s");
            sb.AppendLine("SUNIONSTORE {p}u {p}j");
            sb.AppendLine("OBJECT ENCODING {p}u");
            return sb.ToString();
        }

        private static string LargeSetScript()
        {
            StringBuilder sb = new StringBuilder();
            for (int start = 0; start < 600; start += 100)
            {
                sb.Append("SADD {p}big");
                for (int v = start; v < start + 100; v++) sb.Append(" member").Append(v.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine();
            }
            sb.AppendLine("SCARD {p}big");
            sb.AppendLine("OBJECT ENCODING {p}big");
            sb.AppendLine("SISMEMBER {p}big member599");
            sb.AppendLine("SMISMEMBER {p}big member0 member600");
            sb.AppendLine("SADD {p}few member1 member2 nope");
            sb.AppendLine("@unordered SINTER {p}big {p}few");
            sb.AppendLine("SINTERCARD 2 {p}big {p}few");
            sb.AppendLine("SDIFF {p}few {p}big");
            sb.AppendLine("@len SRANDMEMBER {p}big 10");
            sb.AppendLine("@len SRANDMEMBER {p}big -700");
            sb.AppendLine("SUNIONSTORE {p}all {p}big {p}few");
            sb.AppendLine("SDIFFSTORE {p}rest {p}all {p}big");
            sb.AppendLine("SCARD {p}rest");
            sb.AppendLine("OBJECT ENCODING {p}all");
            sb.AppendLine("@len SPOP {p}big 100");
            sb.AppendLine("SCARD {p}big");
            return sb.ToString();
        }

        private static string WrongTypeScript()
        {
            return @"
SET {p}str v
SADD {p}set a
SADD {p}str a
SREM {p}str a
SMEMBERS {p}str
SISMEMBER {p}str a
SMISMEMBER {p}str a b
SCARD {p}str
SPOP {p}str
SPOP {p}str 2
SRANDMEMBER {p}str
SRANDMEMBER {p}str 2
SMOVE {p}str {p}set a
SMOVE {p}set {p}str a
SINTER {p}str
SINTER {p}set {p}str
SUNION {p}set {p}str
SDIFF {p}set {p}str
SDIFF {p}str {p}set
SINTERSTORE {p}d {p}set {p}str
SUNIONSTORE {p}d {p}str
SDIFFSTORE {p}d {p}set {p}str
EXISTS {p}d
SINTERCARD 2 {p}set {p}str
SUNIONCARD 2 {p}set {p}str
SDIFFCARD 2 {p}set {p}str
SSCAN {p}str 0
GET {p}str
LPUSH {p}l x
SADD {p}l a
SCARD {p}l
HSET {p}h f v
SMEMBERS {p}h
ZADD {p}z 1 a
SISMEMBER {p}z a
SINTER {p}z
SUNIONSTORE {p}u {p}z
SADD {p}set2 a
SDIFF {p}missing {p}str
SINTER {p}missing {p}str
";
        }

        private static TestCaseDescriptor Uniformity()
        {
            return SetFamilyCaseKit.PxCase(SuiteId, "T-SETD-12", "SPOP and SRANDMEMBER pick members uniformly (chi-square, 10 members, 1,000 draws)", async (px, p, ct) =>
            {
                string key = p + "u";
                string[] add = new string[12];
                add[0] = "SADD";
                add[1] = key;
                for (int i = 0; i < 10; i++) add[i + 2] = "m" + i.ToString(CultureInfo.InvariantCulture);
                await px.CommandAsync(add);
                Dictionary<string, int> popCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                Dictionary<string, int> randCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int draw = 0; draw < 1000; draw++)
                {
                    List<string> popped = SetFamilyCaseKit.Bulks(await px.CommandAsync("SPOP", key));
                    Check.Equal(1, popped.Count, "one member popped");
                    popCounts[popped[0]] = (popCounts.TryGetValue(popped[0], out int c) ? c : 0) + 1;
                    SetFamilyCaseKit.Ok(await px.CommandAsync("SADD", key, popped[0]));
                    List<string> rand = SetFamilyCaseKit.Bulks(await px.CommandAsync("SRANDMEMBER", key));
                    randCounts[rand[0]] = (randCounts.TryGetValue(rand[0], out int r) ? r : 0) + 1;
                }
                // Chi-square with 9 degrees of freedom; 27.88 is the 0.001 critical value.
                Check.True(ChiSquare(popCounts) < 27.88, "SPOP uniform: " + Describe(popCounts));
                Check.True(ChiSquare(randCounts) < 27.88, "SRANDMEMBER uniform: " + Describe(randCounts));
                Check.Equal(10L, SetFamilyCaseKit.Int(await px.CommandAsync("SCARD", key)), "the set is intact");
            });
        }

        private static double ChiSquare(Dictionary<string, int> counts)
        {
            double expected = 100.0;
            double sum = 0;
            for (int i = 0; i < 10; i++)
            {
                int observed = counts.TryGetValue("m" + i.ToString(CultureInfo.InvariantCulture), out int c) ? c : 0;
                sum += (observed - expected) * (observed - expected) / expected;
            }
            return sum;
        }

        private static string Describe(Dictionary<string, int> counts)
        {
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, int> kv in counts) parts.Add(kv.Key + "=" + kv.Value.ToString(CultureInfo.InvariantCulture));
            parts.Sort(StringComparer.Ordinal);
            return String.Join(",", parts);
        }

        private static TestCaseDescriptor ScanCoverage()
        {
            return SetFamilyCaseKit.PxCase(SuiteId, "T-SETD-41", "SSCAN with COUNT over a 1,000-member set visits every member and ends at cursor 0", async (px, p, ct) =>
            {
                string key = p + "big";
                for (int start = 0; start < 1000; start += 250)
                {
                    List<string> add = new List<string> { "SADD", key };
                    for (int i = start; i < start + 250; i++) add.Add("m" + i.ToString(CultureInfo.InvariantCulture));
                    await px.CommandAsync(add.ToArray());
                }
                foreach (string count in new string[] { "1", "10", "100", "5000" })
                {
                    HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                    string cursor = "0";
                    int calls = 0;
                    do
                    {
                        List<string> items = SetFamilyCaseKit.Bulks(await px.CommandAsync("SSCAN", key, cursor, "COUNT", count));
                        cursor = items[0];
                        for (int i = 1; i < items.Count; i++) seen.Add(items[i]);
                        calls++;
                        Check.True(calls < 5000, "the scan ends");
                    }
                    while (cursor != "0");
                    Check.Equal(1000, seen.Count, "every member seen with COUNT " + count);
                    if (count == "1") Check.True(calls > 10, "COUNT 1 pages: " + calls);
                }
                HashSet<string> matched = new HashSet<string>(StringComparer.Ordinal);
                string c2 = "0";
                do
                {
                    List<string> items = SetFamilyCaseKit.Bulks(await px.CommandAsync("SSCAN", key, c2, "MATCH", "m9*", "COUNT", "50"));
                    c2 = items[0];
                    for (int i = 1; i < items.Count; i++) matched.Add(items[i]);
                }
                while (c2 != "0");
                Check.Equal(111, matched.Count, "MATCH m9* over pages");
            });
        }

        private static TestCaseDescriptor ConcurrentAdd()
        {
            return SetFamilyCaseKit.WorkersCase(SuiteId, "T-SETD-44", "200 concurrent workers SADD into one set (two nodes on Durable)", 200, async (pool, ct) =>
            {
                ConcurrentBag<long> added = new ConcurrentBag<long>();
                await SetFamilyCaseKit.Parallel(200, async i =>
                {
                    for (int j = 0; j < 10; j++)
                    {
                        // Each worker adds its own member and a shared one.
                        added.Add(SetFamilyCaseKit.Int(await pool.Run(i, ct, "SADD", "@s", "w" + i.ToString(CultureInfo.InvariantCulture) + ":" + j.ToString(CultureInfo.InvariantCulture), "shared" + j.ToString(CultureInfo.InvariantCulture))));
                    }
                });
                long total = 0;
                foreach (long a in added) total += a;
                Check.Equal(2010L, SetFamilyCaseKit.Int(await pool.Run(0, ct, "SCARD", "@s")), "every distinct member landed once");
                Check.Equal(2010L, total, "the SADD replies count each member once across all workers");
            });
        }

        private static TestCaseDescriptor StoreDeadlock()
        {
            return SetFamilyCaseKit.WorkersCase(SuiteId, "T-SETD-45", "Store commands over crossing key orders never deadlock (5 seconds, two nodes on Durable)", 8, async (pool, ct) =>
            {
                SetFamilyCaseKit.Ok(await pool.Run(0, ct, "SADD", "@a", "1", "2", "3"));
                SetFamilyCaseKit.Ok(await pool.Run(0, ct, "SADD", "@b", "3", "4", "5"));
                SetFamilyCaseKit.Ok(await pool.Run(0, ct, "SADD", "@c", "5", "6", "1"));
                DateTime until = DateTime.UtcNow.AddSeconds(5);
                long ops = 0;
                await SetFamilyCaseKit.Parallel(8, async i =>
                {
                    string[] order = i % 3 == 0 ? new string[] { "@a", "@b", "@c" } : i % 3 == 1 ? new string[] { "@c", "@b", "@a" } : new string[] { "@b", "@c", "@a" };
                    while (DateTime.UtcNow < until)
                    {
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "SUNIONSTORE", order[0], order[0], order[1], order[2]));
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "SINTERSTORE", "@x" + (i % 2).ToString(CultureInfo.InvariantCulture), order[2], order[1]));
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "SDIFFSTORE", order[1], order[1], "@x0"));
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "SMOVE", order[2], order[0], "1"));
                        SetFamilyCaseKit.Ok(await pool.Run(i, ct, "SADD", order[2], "1", "3", "5"));
                        Interlocked.Add(ref ops, 5);
                    }
                });
                Check.True(ops > 50, "work was done: " + ops.ToString(CultureInfo.InvariantCulture));
                SetFamilyCaseKit.Ok(await pool.Run(1, ct, "SUNION", "@a", "@b", "@c"));
            });
        }

        private static TestCaseDescriptor BinaryMembers()
        {
            RedisScript script = new RedisScript("T-SETD-46");
            byte[] k = Encoding.ASCII.GetBytes("{p}bin");
            byte[] zero = new byte[] { 0, 1, 0 };
            byte[] high = new byte[] { 0xFF, 0xFE, 0x80 };
            byte[] crlf = Encoding.ASCII.GetBytes("a\r\nb");
            byte[] utf = Encoding.UTF8.GetBytes("é中");
            script.AddBinary(RedisCompareModeEnum.Exact, B("SADD"), k, zero, high, crlf, utf);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SADD"), k, zero);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SISMEMBER"), k, high);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SISMEMBER"), k, new byte[] { 0, 1 });
            script.AddBinary(RedisCompareModeEnum.Unordered, B("SMEMBERS"), k);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SMOVE"), k, Encoding.ASCII.GetBytes("{p}bin2"), crlf);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SMEMBERS"), Encoding.ASCII.GetBytes("{p}bin2"));
            script.AddBinary(RedisCompareModeEnum.Exact, B("SREM"), k, utf, zero);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SMEMBERS"), k);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SADD"), B("{p}bin3"), high);
            script.AddBinary(RedisCompareModeEnum.Exact, B("SMEMBERS"), B("{p}bin3"));
            script.AddBinary(RedisCompareModeEnum.Exact, B("SINTER"), k, B("{p}bin3"));
            script.AddBinary(RedisCompareModeEnum.Exact, B("SINTERCARD"), B("2"), k, B("{p}bin3"));
            script.AddBinary(RedisCompareModeEnum.Exact, B("SSCAN"), B("{p}bin3"), B("0"));
            return RedisParityRunner.Case(SuiteId, "T-SETD-46", "T-SETD-46: Binary members", script);
        }

        private static TestCaseDescriptor Events()
        {
            return SetFamilyCaseKit.EventCase(SuiteId, "T-SETD-47", "Set writes publish Modified with the Redis event name; no-ops publish nothing; emptying deletes", async (engine, context, sub, ct) =>
            {
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sadd", ValueTypeEnum.Set, false, "SADD", "s", "a", "b");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sadd", ValueTypeEnum.Set, true, "SADD", "s", "c");
                Check.Equal(":0\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "SADD", "s", "c"), "a no-op SADD");
                Check.Equal(":0\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "SREM", "s", "zz"), "a no-op SREM");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "srem", ValueTypeEnum.Set, true, "SREM", "s", "c");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sadd", ValueTypeEnum.Set, false, "SADD", "p", "x", "y");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "spop", ValueTypeEnum.Set, true, "SPOP", "p");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sadd", ValueTypeEnum.Set, false, "SADD", "t", "z");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sunionstore", ValueTypeEnum.Set, false, "SUNIONSTORE", "d", "s", "t");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sdiffstore", ValueTypeEnum.Set, false, "SDIFFSTORE", "d", "d", "t");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "sinterstore", ValueTypeEnum.Set, false, "SINTERSTORE", "d", "s");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "srem", ValueTypeEnum.Set, true, "SREM", "s", "b");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "srem", ValueTypeEnum.Set, true, "SMOVE", "s", "t", "a");
                ObjectEvent? deleted = await SetFamilyCaseKit.NextMatchingAsync(sub, ObjectEventTypeEnum.Deleted, null);
                Check.NotNull(deleted, "the emptied source of SMOVE is deleted");
                Check.Equal("s", deleted!.Key, "deleted key");
                await SetFamilyCaseKit.ExpectEventAsync(sub, engine, context, ct, "srem", ValueTypeEnum.Set, true, "SREM", "t", "a", "z");
                ObjectEvent? gone = await SetFamilyCaseKit.NextMatchingAsync(sub, ObjectEventTypeEnum.Deleted, null);
                Check.NotNull(gone, "removing the last member deletes the key");
                Check.Equal("t", gone!.Key, "deleted key");
                Check.Equal(":0\r\n", await SetFamilyCaseKit.Exec(engine, context, ct, "SINTERSTORE", "d", "missing"), "empty store result");
                ObjectEvent? cleared = await SetFamilyCaseKit.NextMatchingAsync(sub, ObjectEventTypeEnum.Deleted, null);
                Check.NotNull(cleared, "an empty store result deletes the destination");
                Check.Equal("d", cleared!.Key, "deleted destination");
            });
        }

        private static byte[] B(string text)
        {
            return Encoding.ASCII.GetBytes(text);
        }

        #endregion
    }
}
