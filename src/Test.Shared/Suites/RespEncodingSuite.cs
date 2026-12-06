namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-ENC (M10-06): <c>OBJECT ENCODING</c> after values grow and shrink (sets and sorted sets never return to a
    /// smaller encoding; lists return to <c>listpack</c> only under half a node after a shrinking command), empty
    /// values deleting their key, and <c>WRONGTYPE</c> across families, as parity scripts against the pinned Redis.
    /// Built for Durable and retargeted to Memory.
    /// </summary>
    public static class RespEncodingSuite
    {
        private const string Suite = "RespEncoding";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.Add(Case("T-ENC-01", "Sets keep hashtable and listpack after shrinking; intset only while every member is an integer", SetScript()));
            cases.Add(Case("T-ENC-02", "Sorted sets and geo keys keep btree after shrinking", SortedSetScript()));
            cases.Add(Case("T-ENC-03", "Lists become quicklist past one node and return to listpack under half a node after a shrinking command", ListScript()));
            cases.Add(Case("T-ENC-04", "Hashes keep hashtable after shrinking; COPY and RENAME keep every encoding", CopyScript()));
            cases.Add(Case("T-ENC-05", "Removing the last member deletes the key, for every command that can", EmptyScript()));
            cases.Add(Case("T-ENC-06", "WRONGTYPE for every family against every other type", WrongTypeScript()));
            cases.Add(RespCollectionCases.Engine(Suite, "T-ENC-07", "T-ENC-07: Sorted-set and geo writes publish Modified with the Redis event name; the emptied set publishes Deleted (keyspace delivery is M12)", async (engine, context, stack, ct) =>
            {
                using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                {
                    string[][] steps = new string[][]
                    {
                        new string[] { "zadd", "ZADD", "z", "1", "a", "2", "b", "3", "c", "4", "d", "5", "e", "6", "f" },
                        new string[] { "zincr", "ZINCRBY", "z", "10", "a" },
                        new string[] { "zincr", "ZADD", "z", "INCR", "1", "b" },
                        new string[] { "zrem", "ZREM", "z", "c" },
                        new string[] { "zremrangebyscore", "ZREMRANGEBYSCORE", "z", "4", "4" },
                        new string[] { "zremrangebyrank", "ZREMRANGEBYRANK", "z", "0", "0" },
                        new string[] { "zpopmin", "ZPOPMIN", "z" },
                        new string[] { "zpopmax", "ZPOPMAX", "z" },
                        new string[] { "zadd", "GEOADD", "z", "10", "10", "g1", "11", "11", "g2" },
                        new string[] { "zpopmin", "ZMPOP", "1", "z", "MIN" },
                        new string[] { "zunionstore", "ZUNIONSTORE", "u", "1", "z" },
                        new string[] { "zrangestore", "ZRANGESTORE", "r", "z", "0", "-1" },
                        new string[] { "zremrangebylex", "ZREMRANGEBYLEX", "r", "-", "+" }
                    };
                    foreach (string[] step in steps)
                    {
                        string[] args = new string[step.Length - 1];
                        Array.Copy(step, 1, args, 0, args.Length);
                        RespCollectionCases.Ok(await EngineScript.ExecuteAsync(engine, context, args, ct));
                        ObjectEvent? evt = await RespCollectionCases.NextAsync(sub, step[0] == "zremrangebylex" ? ObjectEventTypeEnum.Deleted : ObjectEventTypeEnum.Modified, step[0] == "zremrangebylex" ? null : step[0]);
                        Check.NotNull(evt, step[0] + " after " + step[1]);
                    }
                    Check.Equal(":0\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "EXISTS", "r" }, ct), "emptied set deleted");
                }
            }));
            cases.Add(RespCollectionCases.Engine(Suite, "T-ENC-08", "T-ENC-08: A restored set or sorted set past the listpack limits keeps hashtable and btree after shrinking (Redis 8.12.1 does)", async (engine, context, stack, ct) =>
            {
                string[] sadd = new string[202];
                string[] zadd = new string[402];
                sadd[0] = "SADD";
                sadd[1] = "s";
                zadd[0] = "ZADD";
                zadd[1] = "z";
                for (int i = 0; i < 200; i++)
                {
                    sadd[i + 2] = "m" + i.ToString(CultureInfo.InvariantCulture);
                    zadd[(i * 2) + 2] = i.ToString(CultureInfo.InvariantCulture);
                    zadd[(i * 2) + 3] = "m" + i.ToString(CultureInfo.InvariantCulture);
                }
                RespCollectionCases.Ok(await EngineScript.ExecuteAsync(engine, context, sadd, ct));
                RespCollectionCases.Ok(await EngineScript.ExecuteAsync(engine, context, zadd, ct));
                string[] keys = new string[] { "s", "z" };
                foreach (string key in keys)
                {
                    DumpResult dumped = await engine.DumpAsync(context, new KeyRequest { Key = key }, ct);
                    Check.NotNull(dumped.Payload, "DUMP " + key);
                    await engine.RestoreAsync(context, new RestoreRequest { Key = key + "2", Payload = dumped.Payload! }, ct);
                }
                string[] srem = new string[201];
                string[] zrem = new string[201];
                srem[0] = "SREM";
                srem[1] = "s2";
                zrem[0] = "ZREM";
                zrem[1] = "z2";
                for (int i = 1; i < 200; i++)
                {
                    srem[i + 1] = "m" + i.ToString(CultureInfo.InvariantCulture);
                    zrem[i + 1] = srem[i + 1];
                }
                Check.Equal(":199\r\n", await EngineScript.ExecuteAsync(engine, context, srem, ct), "SREM");
                Check.Equal(":199\r\n", await EngineScript.ExecuteAsync(engine, context, zrem, ct), "ZREM");
                string set = await EngineScript.ExecuteAsync(engine, context, new string[] { "OBJECT", "ENCODING", "s2" }, ct);
                string zset = await EngineScript.ExecuteAsync(engine, context, new string[] { "OBJECT", "ENCODING", "z2" }, ct);
                Check.True(set.EndsWith("\r\nhashtable\r\n", StringComparison.Ordinal) || set == "+hashtable\r\n", "restored set after shrinking: " + set.TrimEnd());
                Check.True(zset.EndsWith("\r\nbtree\r\n", StringComparison.Ordinal) || zset == "+btree\r\n", "restored sorted set after shrinking: " + zset.TrimEnd());
            }));
            return new TestSuiteDescriptor(Suite, "T-ENC: encodings, empty values, and WRONGTYPE (M10-06)", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, string text)
        {
            return RedisParityRunner.Case(Suite, id, id + ": " + name, RedisScript.Parse(id, text));
        }

        private static string Members(string prefix, int from, int count, int pad)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = from; i < from + count; i++)
            {
                sb.Append(' ').Append(prefix);
                if (pad > 0) sb.Append(new string('x', pad));
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string Scored(int from, int count, int pad)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = from; i < from + count; i++) sb.Append(' ').Append(i.ToString(CultureInfo.InvariantCulture)).Append(" m").Append(new string('y', pad)).Append(i.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static string SetScript()
        {
            StringBuilder sb = new StringBuilder();
            // Past the listpack entries, then down to one member.
            sb.AppendLine("SADD {p}big" + Members("m", 0, 200, 0));
            sb.AppendLine("OBJECT ENCODING {p}big");
            sb.AppendLine("SREM {p}big" + Members("m", 1, 199, 0));
            sb.AppendLine("SCARD {p}big");
            sb.AppendLine("OBJECT ENCODING {p}big");
            sb.AppendLine("SADD {p}big q");
            sb.AppendLine("OBJECT ENCODING {p}big");
            // An intset that took a string member, then lost it.
            sb.AppendLine("SADD {p}ints 1 2 3");
            sb.AppendLine("OBJECT ENCODING {p}ints");
            sb.AppendLine("SADD {p}ints x");
            sb.AppendLine("OBJECT ENCODING {p}ints");
            sb.AppendLine("SREM {p}ints x");
            sb.AppendLine("OBJECT ENCODING {p}ints");
            sb.AppendLine("SADD {p}ints 4");
            sb.AppendLine("OBJECT ENCODING {p}ints");
            // An intset past set-max-intset-entries, then shrunk.
            StringBuilder ints = new StringBuilder();
            for (int i = 0; i < 600; i++) ints.Append(' ').Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("SADD {p}many" + ints);
            sb.AppendLine("OBJECT ENCODING {p}many");
            StringBuilder drop = new StringBuilder();
            for (int i = 1; i < 600; i++) drop.Append(' ').Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("SREM {p}many" + drop);
            sb.AppendLine("OBJECT ENCODING {p}many");
            // A long member, then removed.
            sb.AppendLine("SADD {p}long a " + new string('z', 70));
            sb.AppendLine("OBJECT ENCODING {p}long");
            sb.AppendLine("SREM {p}long " + new string('z', 70));
            sb.AppendLine("OBJECT ENCODING {p}long");
            // Shrinking by SPOP, SMOVE, and a store over the key.
            sb.AppendLine("SADD {p}pop" + Members("p", 0, 150, 0));
            sb.AppendLine("@len SPOP {p}pop 149");
            sb.AppendLine("OBJECT ENCODING {p}pop");
            sb.AppendLine("SADD {p}mv" + Members("v", 0, 130, 0));
            sb.AppendLine("SREM {p}mv" + Members("v", 0, 129, 0));
            sb.AppendLine("SMOVE {p}mv {p}dst v129");
            sb.AppendLine("OBJECT ENCODING {p}dst");
            sb.AppendLine("SADD {p}mv a");
            sb.AppendLine("OBJECT ENCODING {p}mv");
            sb.AppendLine("SUNIONSTORE {p}big {p}ints");
            sb.AppendLine("OBJECT ENCODING {p}big");
            return sb.ToString();
        }

        private static string SortedSetScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("ZADD {p}z" + Scored(0, 200, 0));
            sb.AppendLine("OBJECT ENCODING {p}z");
            sb.AppendLine("ZREMRANGEBYRANK {p}z 1 -1");
            sb.AppendLine("ZCARD {p}z");
            sb.AppendLine("OBJECT ENCODING {p}z");
            sb.AppendLine("ZADD {p}z 5 q");
            sb.AppendLine("OBJECT ENCODING {p}z");
            sb.AppendLine("ZADD {p}l 1 a 2 " + new string('w', 80));
            sb.AppendLine("OBJECT ENCODING {p}l");
            sb.AppendLine("ZREM {p}l " + new string('w', 80));
            sb.AppendLine("OBJECT ENCODING {p}l");
            sb.AppendLine("ZINCRBY {p}l 1 a");
            sb.AppendLine("OBJECT ENCODING {p}l");
            sb.AppendLine("ZADD {p}small 1 a 2 b");
            sb.AppendLine("OBJECT ENCODING {p}small");
            StringBuilder geo = new StringBuilder("GEOADD {p}g");
            for (int i = 0; i < 140; i++) geo.Append(' ').Append((10 + i * 0.01).ToString("0.00", CultureInfo.InvariantCulture)).Append(' ').Append((40 + i * 0.01).ToString("0.00", CultureInfo.InvariantCulture)).Append(" p").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine(geo.ToString());
            sb.AppendLine("OBJECT ENCODING {p}g");
            sb.AppendLine("ZREMRANGEBYRANK {p}g 2 -1");
            sb.AppendLine("OBJECT ENCODING {p}g");
            sb.AppendLine("GEOADD {p}g 11 41 again");
            sb.AppendLine("OBJECT ENCODING {p}g");
            sb.AppendLine("ZADD {p}g 1 plain");
            sb.AppendLine("OBJECT ENCODING {p}g");
            sb.AppendLine("ZADD {p}pm" + Scored(0, 130, 0));
            sb.AppendLine("@len ZPOPMIN {p}pm 129");
            sb.AppendLine("OBJECT ENCODING {p}pm");
            sb.AppendLine("ZUNIONSTORE {p}z 1 {p}small");
            sb.AppendLine("OBJECT ENCODING {p}z");
            return sb.ToString();
        }

        private static string ListScript()
        {
            StringBuilder sb = new StringBuilder();
            string e100 = new string('e', 100);
            sb.AppendLine("RPUSH {p}a" + Repeat(" " + e100, 60));
            sb.AppendLine("OBJECT ENCODING {p}a");
            sb.AppendLine("RPUSH {p}a" + Repeat(" " + e100, 30));
            sb.AppendLine("OBJECT ENCODING {p}a");
            sb.AppendLine("LLEN {p}a");
            sb.AppendLine("@len RPOP {p}a 30");
            sb.AppendLine("OBJECT ENCODING {p}a");
            sb.AppendLine("@len RPOP {p}a 25");
            sb.AppendLine("OBJECT ENCODING {p}a");
            sb.AppendLine("RPUSH {p}a" + Repeat(" " + e100, 30));
            sb.AppendLine("OBJECT ENCODING {p}a");
            sb.AppendLine("LINDEX {p}a 0");
            // Shrinking by LTRIM, LREM, and LSET from one big element.
            sb.AppendLine("RPUSH {p}t" + Repeat(" " + e100, 90));
            sb.AppendLine("OBJECT ENCODING {p}t");
            sb.AppendLine("LTRIM {p}t 0 9");
            sb.AppendLine("OBJECT ENCODING {p}t");
            sb.AppendLine("RPUSH {p}r" + Repeat(" " + e100, 85) + " x");
            sb.AppendLine("OBJECT ENCODING {p}r");
            sb.AppendLine("LREM {p}r 0 " + e100);
            sb.AppendLine("OBJECT ENCODING {p}r");
            sb.AppendLine("RPUSH {p}s a " + new string('b', 9000));
            sb.AppendLine("OBJECT ENCODING {p}s");
            sb.AppendLine("RPOP {p}s");
            sb.AppendLine("OBJECT ENCODING {p}s");
            // A list over half a node stays a quicklist after an LPOP.
            sb.AppendLine("RPUSH {p}h" + Repeat(" " + e100, 90));
            sb.AppendLine("@len LPOP {p}h 40");
            sb.AppendLine("OBJECT ENCODING {p}h");
            sb.AppendLine("LPUSH {p}small a b");
            sb.AppendLine("OBJECT ENCODING {p}small");
            return sb.ToString();
        }

        private static string CopyScript()
        {
            StringBuilder sb = new StringBuilder();
            // Fields f0, f2, ..., f598 (each followed by its value) and "last".
            sb.AppendLine("HSET {p}h" + Members("f", 0, 600, 0) + " last v");
            sb.AppendLine("OBJECT ENCODING {p}h");
            StringBuilder fields = new StringBuilder();
            for (int i = 0; i < 600; i += 2) fields.Append(" f").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("HDEL {p}h" + fields);
            sb.AppendLine("HLEN {p}h");
            sb.AppendLine("OBJECT ENCODING {p}h");
            sb.AppendLine("COPY {p}h {p}h2");
            sb.AppendLine("OBJECT ENCODING {p}h2");
            sb.AppendLine("SADD {p}s" + Members("m", 0, 200, 0));
            sb.AppendLine("SREM {p}s" + Members("m", 1, 199, 0));
            sb.AppendLine("ZADD {p}z" + Scored(0, 200, 0));
            sb.AppendLine("ZREMRANGEBYRANK {p}z 1 -1");
            sb.AppendLine("OBJECT ENCODING {p}s");
            sb.AppendLine("OBJECT ENCODING {p}z");
            sb.AppendLine("COPY {p}s {p}s2");
            sb.AppendLine("COPY {p}z {p}z2");
            sb.AppendLine("OBJECT ENCODING {p}s2");
            sb.AppendLine("OBJECT ENCODING {p}z2");
            sb.AppendLine("RENAME {p}s {p}s3");
            sb.AppendLine("RENAME {p}z {p}z3");
            sb.AppendLine("OBJECT ENCODING {p}s3");
            sb.AppendLine("OBJECT ENCODING {p}z3");
            sb.AppendLine("SREM {p}s3 m0");
            sb.AppendLine("EXISTS {p}s3");
            sb.AppendLine("SADD {p}s3 1");
            sb.AppendLine("OBJECT ENCODING {p}s3");
            return sb.ToString();
        }

        private static string EmptyScript()
        {
            return @"
HSET {p}h f v
HDEL {p}h f
EXISTS {p}h
HSET {p}h f v
HGETDEL {p}h FIELDS 1 f
EXISTS {p}h
RPUSH {p}l a b
LPOP {p}l 2
EXISTS {p}l
RPUSH {p}l a
RPOP {p}l
EXISTS {p}l
RPUSH {p}l a b
LTRIM {p}l 5 10
EXISTS {p}l
RPUSH {p}l a a
LREM {p}l 0 a
EXISTS {p}l
RPUSH {p}l a
LMOVE {p}l {p}l2 LEFT RIGHT
EXISTS {p}l {p}l2
LMPOP 1 {p}l2 LEFT COUNT 5
EXISTS {p}l2
SADD {p}s a
SREM {p}s a
EXISTS {p}s
SADD {p}s a b
@unordered SPOP {p}s 5
EXISTS {p}s
SADD {p}s a
SMOVE {p}s {p}s2 a
EXISTS {p}s {p}s2
SADD {p}s a
SINTERSTORE {p}s {p}none
EXISTS {p}s
ZADD {p}z 1 a 2 b
ZREM {p}z a b
EXISTS {p}z
ZADD {p}z 1 a 2 b
ZREMRANGEBYSCORE {p}z -inf +inf
EXISTS {p}z
ZADD {p}z 1 a
ZPOPMAX {p}z
EXISTS {p}z
ZADD {p}z 1 a
ZREMRANGEBYLEX {p}z - +
EXISTS {p}z
ZADD {p}z 1 a
ZMPOP 1 {p}z MIN COUNT 3
EXISTS {p}z
GEOADD {p}g 10 10 a
ZREM {p}g a
EXISTS {p}g
XADD {p}x 1-1 f v
XDEL {p}x 1-1
EXISTS {p}x
XLEN {p}x
";
        }

        private static string WrongTypeScript()
        {
            return @"
SET {p}str v
HSET {p}hash f v
RPUSH {p}list a
SADD {p}set a
ZADD {p}zset 1 a
XADD {p}stream 1-1 f v
GET {p}hash
APPEND {p}list x
INCR {p}set
SETRANGE {p}zset 0 x
GETRANGE {p}stream 0 1
STRLEN {p}hash
HGET {p}str f
HSET {p}list f v
HLEN {p}set
HGETALL {p}zset
HINCRBY {p}stream f 1
LPUSH {p}str a
LRANGE {p}hash 0 -1
LLEN {p}set
LPOP {p}zset
RPOPLPUSH {p}list {p}hash
LMOVE {p}set {p}list LEFT LEFT
SADD {p}str a
SMEMBERS {p}hash
SCARD {p}list
SISMEMBER {p}zset a
SINTER {p}set {p}list
SUNIONSTORE {p}d {p}set {p}zset
ZADD {p}str 1 a
ZRANGE {p}hash 0 -1
ZCARD {p}list
ZSCORE {p}set a
ZUNIONSTORE {p}d 2 {p}zset {p}list
ZINTER 2 {p}zset {p}set
GEOADD {p}hash 1 1 a
GEODIST {p}list a b
XADD {p}str * f v
XRANGE {p}hash - +
XLEN {p}set
XREAD STREAMS {p}zset 0
PFADD {p}hash a
PFCOUNT {p}list
SETBIT {p}set 1 1
BITCOUNT {p}zset
JSON.GET {p}hash
BF.ADD {p}list x
TS.ADD {p}set 1 1
VADD {p}zset VALUES 2 1 0 a
TYPE {p}d
";
        }

        private static string Repeat(string text, int times)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < times; i++) sb.Append(text);
            return sb.ToString();
        }
    }
}
