namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-RPS for time series (T-TSR-60 to 66, M11C-03): the <c>TS.*</c> commands over RESP against the pinned Redis
    /// and the current target, in RESP2 and RESP3. The captured groups of <see cref="TimeSeriesReferenceSuite"/> run
    /// live (in database 0, where they were captured), followed by the keyspace, command-table, multi-key, and
    /// compaction blocks. Built for Durable and retargeted to Memory.
    /// </summary>
    public static class RespTimeSeriesSuite
    {
        private const string Suite = "RespTimeSeries";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            List<RedisScript> captured = new List<RedisScript>();
            foreach (TimeSeriesReferenceSuite.VectorGroup g in TimeSeriesReferenceSuite.LoadVectors())
            {
                RedisScript script = CapturedRedisScripts.TimeSeries(g);
                script.MemoryOnly = TimeSeriesReferenceSuite.ChunkDictionaryGroups.Contains(g.Id);
                captured.Add(script);
            }
            int half = (captured.Count + 1) / 2;
            cases.Add(Redis8ParityKit.Scripts(Suite, "T-TSR-60", "Captured time series groups, first half, live over RESP (" + half + " groups)", captured.GetRange(0, half)));
            cases.Add(Redis8ParityKit.Scripts(Suite, "T-TSR-61", "Captured time series groups, second half, live over RESP (" + (captured.Count - half) + " groups)", captured.GetRange(half, captured.Count - half)));

            RedisScript keyspace = Redis8ParityKit.Keyspace("T-TSR-62 keyspace",
                new string[] { "TS.CREATE {k} RETENTION 0 LABELS kind keyspace", "TS.MADD {k} 1000 1 {k} 2000 2.5" },
                new string[] { "TS.GET {k}", "TS.RANGE {k} - +", "TS.REVRANGE {k} - + COUNT 1", "TS.RANGE {k} - + AGGREGATION sum 1000" },
                new string[] { "TS.ADD {k} 3000 3", "TS.INCRBY {k} 1 TIMESTAMP 4000", "TS.DEL {k} 1000 1000" });
            cases.Add(Redis8ParityKit.KeyspaceCase(Suite, "T-TSR-62", "TYPE, OBJECT, MEMORY USAGE, COPY, RENAME, DEL, expiry, WRONGTYPE, and SCAN TYPE TSDB-TYPE", keyspace, "TSDB-TYPE"));

            cases.Add(Redis8ParityKit.Scripts(Suite, "T-TSR-63", "COMMAND INFO and DOCS and arity errors for every TS command",
                new RedisScript[] { Redis8ParityKit.CommandTable("T-TSR-63", null, DataTypeFamilyEnum.TimeSeries) }));

            cases.Add(Redis8ParityKit.Script(Suite, "T-TSR-64", "MGET, MRANGE, MREVRANGE, QUERYINDEX with filters, labels, GROUPBY, and REDUCE", @"
TS.CREATE {p}a LABELS g {p} host h1 kind cpu
TS.CREATE {p}b LABELS g {p} host h2 kind cpu
TS.CREATE {p}c LABELS g {p} host h1 kind mem
TS.CREATE {p}d LABELS g {p} host h3
TS.MADD {p}a 1000 1 {p}a 2000 3 {p}b 1000 5 {p}b 3000 7 {p}c 1500 2 {p}c 2500 4
@unordered TS.MGET FILTER g={p}
@unordered TS.MGET WITHLABELS FILTER g={p} kind=cpu
@unordered TS.MGET SELECTED_LABELS host kind FILTER g={p}
@unordered TS.MGET FILTER g={p} kind=
@unordered TS.MGET FILTER g={p} kind!=
@unordered TS.MGET FILTER g={p} host=(h1,h3)
@unordered TS.MGET FILTER g={p} host!=(h1,h3)
@unordered TS.QUERYINDEX g={p} host!=h2
@unordered TS.QUERYINDEX g={p} kind=(cpu,mem)
TS.QUERYINDEX g={p}x
@unordered TS.MRANGE - + FILTER g={p}
@unordered TS.MRANGE - + WITHLABELS FILTER g={p} kind=cpu
@unordered TS.MRANGE 0 2000 SELECTED_LABELS host FILTER g={p}
@unordered TS.MRANGE - + FILTER_BY_VALUE 2 6 FILTER g={p}
@unordered TS.MRANGE - + FILTER_BY_TS 1000 3000 FILTER g={p}
@unordered TS.MRANGE - + COUNT 1 FILTER g={p}
@unordered TS.MREVRANGE - + COUNT 1 FILTER g={p} kind=(cpu,mem)
@unordered TS.MRANGE - + AGGREGATION avg 1000 BUCKETTIMESTAMP mid EMPTY FILTER g={p} kind=cpu
@unordered TS.MRANGE - + AGGREGATION sum 1000 FILTER g={p} GROUPBY host REDUCE max
@unordered TS.MRANGE - + WITHLABELS FILTER g={p} GROUPBY kind REDUCE sum
@unordered TS.MREVRANGE - + FILTER g={p} GROUPBY host REDUCE count
@unordered TS.MRANGE - + FILTER g={p} GROUPBY host REDUCE avg
@unordered TS.MRANGE - + FILTER g={p} GROUPBY host REDUCE range
@unordered TS.MRANGE - + FILTER g={p} GROUPBY host REDUCE std.p
TS.MRANGE - + FILTER g={p} GROUPBY host REDUCE bogus
TS.MRANGE - + FILTER g={p} GROUPBY host
TS.MRANGE - + FILTER
TS.MRANGE - + FILTER g!={p}
TS.MGET FILTER
TS.MGET WITHLABELS SELECTED_LABELS host FILTER g={p}
TS.QUERYINDEX
TS.QUERYINDEX g!={p}
"));

            RedisScript compaction = RedisScript.Parse("T-TSR-65", Compaction());
            compaction.Database = 0;
            cases.Add(Redis8ParityKit.Scripts(Suite, "T-TSR-65", "Compaction rules over RESP: CREATERULE, DELETERULE, LATEST, INFO rules (database 0, see the RedisTimeSeries finding)", new RedisScript[] { compaction }));

            cases.Add(Redis8ParityKit.Script(Suite, "T-TSR-66", "Errors, duplicate policies, ALTER, and RESP3 shapes", @"
TS.CREATE {p}e RETENTION -1
TS.CREATE {p}e RETENTION x
TS.CREATE {p}e CHUNK_SIZE 10
TS.CREATE {p}e ENCODING BOGUS
TS.CREATE {p}e DUPLICATE_POLICY BOGUS
TS.CREATE {p}e LABELS a
TS.CREATE {p}e IGNORE 10
TS.CREATE {p}e IGNORE -1 1
TS.CREATE {p}e DUPLICATE_POLICY LAST IGNORE 5 0.5 LABELS a b
TS.CREATE {p}e
@mask=memoryUsage TS.INFO {p}e
TS.ADD {p}e 1000 1
TS.ADD {p}e 1000 2
TS.ADD {p}e 1003 1.2
TS.ADD {p}e 1010 1.2
TS.ADD {p}e 1000 5 ON_DUPLICATE MIN
TS.ADD {p}e 1000 0 ON_DUPLICATE MAX
TS.ADD {p}e 1000 9 ON_DUPLICATE BLOCK
TS.ADD {p}e 1000 9 ON_DUPLICATE SUM
TS.RANGE {p}e - +
TS.ALTER {p}e DUPLICATE_POLICY BLOCK LABELS x y
TS.ADD {p}e 1010 7
TS.ALTER {p}e RETENTION 100
TS.ALTER {p}e CHUNK_SIZE 7
TS.ALTER {p}e BOGUS
@mask=memoryUsage TS.INFO {p}e
@mask=memoryUsage TS.INFO {p}e DEBUG
TS.ADD {p}e x 1
TS.ADD {p}e 1 x
TS.ADD {p}e -1 1
TS.ADD {p}e 2000 nan
TS.ADD {p}new 5 5 RETENTION 10 LABELS a b
TS.GET {p}new
TS.GET {p}new LATEST
TS.GET {p}missing
TS.RANGE {p}missing - +
TS.INFO {p}missing
TS.DEL {p}missing 0 1
TS.INCRBY {p}missing 1 TIMESTAMP 10
TS.DECRBY {p}missing 1 TIMESTAMP 10
TS.INCRBY {p}missing 1 TIMESTAMP 5
TS.RANGE {p}e 0 x
TS.RANGE {p}e - + AGGREGATION bogus 10
TS.RANGE {p}e - + AGGREGATION avg 0
TS.RANGE {p}e - + AGGREGATION avg 10 BUCKETTIMESTAMP bogus
TS.RANGE {p}e - + ALIGN start AGGREGATION min 7
TS.RANGE {p}e - + ALIGN end AGGREGATION twa 7 EMPTY
TS.RANGE {p}e - + FILTER_BY_TS 1000 1003 FILTER_BY_VALUE 0 2
TS.REVRANGE {p}e - + COUNT 0
SET {p}s v
TS.ADD {p}s 1 1
TS.GET {p}s
TS.RANGE {p}s - +
TS.CREATE {p}s
TS.MADD {p}e 2000 1 {p}s 1 1 {p}missing 1 1 {p}e 1 x
TS.MADD {p}e 2000
"));
            return new TestSuiteDescriptor(Suite, "T-RPS time series over RESP (T-TSR-60 to 66)", cases);
        }

        private static string Compaction()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("TS.CREATE {p}src LABELS g {p}");
            sb.AppendLine("TS.CREATE {p}avg");
            sb.AppendLine("TS.CREATE {p}max");
            sb.AppendLine("TS.CREATERULE {p}src {p}avg AGGREGATION avg 1000");
            sb.AppendLine("TS.CREATERULE {p}src {p}max AGGREGATION max 5000 1000");
            sb.AppendLine("TS.CREATERULE {p}src {p}avg AGGREGATION sum 1000");
            sb.AppendLine("TS.CREATERULE {p}src {p}src AGGREGATION sum 1000");
            sb.AppendLine("TS.CREATERULE {p}avg {p}max AGGREGATION sum 1000");
            sb.AppendLine("TS.CREATERULE {p}src {p}missing AGGREGATION sum 1000");
            sb.AppendLine("TS.CREATERULE {p}src {p}avg AGGREGATION sum 0");
            for (int i = 0; i < 30; i++)
            {
                long ts = 10000 + i * 370;
                sb.AppendLine("TS.ADD {p}src " + ts.ToString(CultureInfo.InvariantCulture) + " " + ((i * 7) % 11 + 0.25).ToString(CultureInfo.InvariantCulture));
            }
            sb.AppendLine("TS.RANGE {p}avg - +");
            sb.AppendLine("TS.RANGE {p}max - +");
            sb.AppendLine("TS.GET {p}avg");
            sb.AppendLine("TS.GET {p}avg LATEST");
            sb.AppendLine("TS.RANGE {p}avg - + LATEST");
            sb.AppendLine("TS.REVRANGE {p}max - + LATEST COUNT 2");
            sb.AppendLine("@mask=memoryUsage TS.INFO {p}src");
            sb.AppendLine("@mask=memoryUsage TS.INFO {p}avg");
            sb.AppendLine("TS.DELETERULE {p}src {p}max");
            sb.AppendLine("TS.DELETERULE {p}src {p}max");
            sb.AppendLine("TS.DELETERULE {p}src {p}missing");
            sb.AppendLine("TS.ADD {p}src 30000 100");
            sb.AppendLine("TS.RANGE {p}max - +");
            sb.AppendLine("TS.GET {p}avg LATEST");
            sb.AppendLine("DEL {p}avg");
            sb.AppendLine("@mask=memoryUsage TS.INFO {p}src");
            sb.AppendLine("TS.ADD {p}src 31000 1");
            sb.AppendLine("@unordered TS.MGET LATEST FILTER g={p}");
            return sb.ToString();
        }
    }
}
