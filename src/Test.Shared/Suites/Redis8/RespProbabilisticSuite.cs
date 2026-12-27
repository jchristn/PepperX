namespace Test.Shared.Suites.Redis8
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.Enums;
    using Test.Shared.Suites.Probabilistic;
    using Touchstone.Core;

    /// <summary>
    /// T-RPS for the probabilistic types (M11B-04): Bloom (T-BLM-23 to 29), Cuckoo (T-CUK-23 to 29), Count-min
    /// (T-CMS-19 to 24), Top-K (T-TPK-17 to 22), and t-digest (T-TDG-19 to 23), each its own suite. The scripts captured
    /// from Redis 8.12.1 run live over RESP against the pinned Redis and the current target in RESP2 and RESP3, followed
    /// by the keyspace, command-table, and scenario blocks. Built for Durable and retargeted to Memory.
    /// </summary>
    public static class RespProbabilisticSuite
    {
        /// <summary>
        /// The Bloom suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Bloom()
        {
            const string suite = "RespBloom";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 23;
            AddCaptured(cases, suite, "BLM", ref n, 2);
            cases.Add(Keyspace(suite, "BLM", ref n, "MBbloom--",
                new string[] { "BF.RESERVE {k} 0.01 100", "BF.MADD {k} a b c" },
                new string[] { "BF.EXISTS {k} a", "BF.MEXISTS {k} a z", "BF.CARD {k}", "BF.INFO {k}" },
                new string[] { "BF.ADD {k} d" }));
            cases.Add(Table(suite, "BLM", ref n, "bf", DataTypeFamilyEnum.Bloom));
            cases.Add(Script(suite, "BLM", ref n, "Scaling, non-scaling, INFO fields, and dumps loaded into a new key", ScalingScript()));
            cases.Add(Script(suite, "BLM", ref n, "Argument and type errors, missing keys, and NOCREATE", @"
BF.ADD {p}missing2 x
BF.EXISTS {p}missing x
BF.MEXISTS {p}missing x y
BF.CARD {p}missing
BF.INFO {p}missing
BF.INFO {p}missing CAPACITY
BF.SCANDUMP {p}missing 0
BF.INSERT {p}nc NOCREATE ITEMS a
BF.INSERT {p}nc NOCREATE CAPACITY 10 ITEMS a
BF.INSERT {p}nc ITEMS
BF.INSERT {p}nc CAPACITY 0 ITEMS a
BF.INSERT {p}nc ERROR 2 ITEMS a
BF.INSERT {p}nc EXPANSION 0 ITEMS a
BF.INSERT {p}nc NONSCALING EXPANSION 2 ITEMS a
BF.INSERT {p}nc BOGUS ITEMS a
BF.RESERVE {p}r 0.01 10 EXPANSION
BF.RESERVE {p}r 0.01 10 EXPANSION 0
BF.RESERVE {p}r 0.01 10 BOGUS
BF.RESERVE {p}r 0.01 10
BF.INFO {p}r BOGUS
BF.INFO {p}r SIZE
BF.INFO {p}r FILTERS
BF.INFO {p}r EXPANSION
SET {p}s v
BF.ADD {p}s x
BF.MADD {p}s x
BF.EXISTS {p}s x
BF.INFO {p}s
BF.CARD {p}s
BF.RESERVE {p}s 0.1 10
CF.ADD {p}r x
CMS.QUERY {p}r x
TOPK.ADD {p}r x
TDIGEST.ADD {p}r 1
TS.ADD {p}r 1 1
JSON.GET {p}r
"));
            cases.Add(Script(suite, "BLM", ref n, "RESP3 shapes of every reply", @"
BF.RESERVE {p}a 0.001 50 EXPANSION 3
BF.ADD {p}a x
BF.ADD {p}a x
BF.MADD {p}a x y z
BF.EXISTS {p}a y
BF.MEXISTS {p}a y q
BF.INSERT {p}a ITEMS y q
BF.CARD {p}a
BF.INFO {p}a
BF.INFO {p}a ITEMS
BF.SCANDUMP {p}a 0
"));
            return new TestSuiteDescriptor(suite, "T-RPS Bloom over RESP (T-BLM-23 to 29)", cases);
        }

        /// <summary>
        /// The Cuckoo suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Cuckoo()
        {
            const string suite = "RespCuckoo";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 23;
            AddCaptured(cases, suite, "CUK", ref n, 2);
            cases.Add(Keyspace(suite, "CUK", ref n, "MBbloomCF",
                new string[] { "CF.RESERVE {k} 100", "CF.INSERT {k} ITEMS a b c" },
                new string[] { "CF.EXISTS {k} a", "CF.MEXISTS {k} a z", "CF.COUNT {k} a", "CF.INFO {k}" },
                new string[] { "CF.ADD {k} d", "CF.DEL {k} a" }));
            cases.Add(Table(suite, "CUK", ref n, "bf", DataTypeFamilyEnum.Cuckoo));
            cases.Add(Script(suite, "CUK", ref n, "Duplicates, ADDNX, INSERTNX, DEL, COUNT, and a filter filling up", FillScript()));
            cases.Add(Script(suite, "CUK", ref n, "Argument and type errors, missing keys, and NOCREATE", @"
CF.ADD {p}new x
CF.EXISTS {p}missing x
CF.MEXISTS {p}missing x y
CF.COUNT {p}missing x
CF.DEL {p}missing x
CF.INFO {p}missing
CF.SCANDUMP {p}missing 0
CF.INSERT {p}nc NOCREATE ITEMS a
CF.INSERTNX {p}nc NOCREATE ITEMS a
CF.INSERT {p}nc ITEMS
CF.INSERT {p}nc CAPACITY 0 ITEMS a
CF.INSERT {p}nc BOGUS ITEMS a
CF.RESERVE {p}r 0
CF.RESERVE {p}r 10 BUCKETSIZE 0
CF.RESERVE {p}r 10 BUCKETSIZE 300
CF.RESERVE {p}r 10 EXPANSION 40000
CF.RESERVE {p}r 10 MAXITERATIONS 0
CF.RESERVE {p}r 10 BOGUS 1
CF.RESERVE {p}r 100 BUCKETSIZE 4 MAXITERATIONS 50 EXPANSION 2
CF.RESERVE {p}r 100
CF.INFO {p}r
CF.LOADCHUNK {p}r 0 x
SET {p}s v
CF.ADD {p}s x
CF.ADDNX {p}s x
CF.EXISTS {p}s x
CF.COUNT {p}s x
CF.DEL {p}s x
CF.INFO {p}s
BF.ADD {p}r x
JSON.GET {p}r
"));
            cases.Add(Script(suite, "CUK", ref n, "RESP3 shapes of every reply", @"
CF.RESERVE {p}a 64 BUCKETSIZE 2
CF.ADD {p}a x
CF.ADDNX {p}a x
CF.INSERT {p}a ITEMS x y
CF.INSERTNX {p}a ITEMS x z
CF.EXISTS {p}a y
CF.MEXISTS {p}a y q
CF.COUNT {p}a x
CF.DEL {p}a x
CF.INFO {p}a
CF.SCANDUMP {p}a 0
"));
            return new TestSuiteDescriptor(suite, "T-RPS Cuckoo over RESP (T-CUK-23 to 29)", cases);
        }

        /// <summary>
        /// The Count-min suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor CountMin()
        {
            const string suite = "RespCountMin";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 19;
            AddCaptured(cases, suite, "CMS", ref n, 1);
            cases.Add(Keyspace(suite, "CMS", ref n, "CMSk-TYPE",
                new string[] { "CMS.INITBYDIM {k} 20 4", "CMS.INCRBY {k} a 3 b 1" },
                new string[] { "CMS.QUERY {k} a b z", "CMS.INFO {k}" },
                new string[] { "CMS.INCRBY {k} a 1" }));
            cases.Add(Table(suite, "CMS", ref n, "bf", DataTypeFamilyEnum.CountMin));
            cases.Add(Script(suite, "CMS", ref n, "INITBYPROB sizing, merges with weights, overflow, and errors", @"
CMS.INITBYPROB {p}p 0.001 0.01
CMS.INFO {p}p
CMS.INITBYPROB {p}q 0.5 0.5
CMS.INFO {p}q
CMS.INITBYPROB {p}x 0 0.5
CMS.INITBYPROB {p}x 1 0.5
CMS.INITBYPROB {p}x 0.1 1
CMS.INITBYDIM {p}x 0 1
CMS.INITBYDIM {p}x 1 0
CMS.INITBYDIM {p}a 10 3
CMS.INITBYDIM {p}a 10 3
CMS.INITBYDIM {p}b 10 3
CMS.INITBYDIM {p}c 11 3
CMS.INCRBY {p}a x 5 y 2
CMS.INCRBY {p}b x 1 z 9
CMS.MERGE {p}d 2 {p}a {p}b
CMS.INITBYDIM {p}d 10 3
CMS.MERGE {p}d 2 {p}a {p}b
CMS.QUERY {p}d x y z
CMS.MERGE {p}d 2 {p}a {p}b WEIGHTS 2 3
CMS.QUERY {p}d x y z
CMS.MERGE {p}d 2 {p}a {p}b WEIGHTS 2
CMS.MERGE {p}d 2 {p}a {p}c
CMS.MERGE {p}d 2 {p}a {p}missing
CMS.MERGE {p}d 0 {p}a
CMS.MERGE {p}d x {p}a
CMS.INCRBY {p}a x -1
CMS.INCRBY {p}a x abc
CMS.INCRBY {p}a x 9223372036854775807
CMS.INCRBY {p}a x 1
CMS.QUERY {p}a x
CMS.INCRBY {p}a x
CMS.INCRBY {p}missing x 1
CMS.QUERY {p}missing x
CMS.INFO {p}missing
SET {p}s v
CMS.QUERY {p}s x
CMS.INCRBY {p}s x 1
CMS.INFO {p}s
CMS.MERGE {p}s 1 {p}a
CMS.INITBYDIM {p}s 1 1
"));
            cases.Add(Script(suite, "CMS", ref n, "RESP3 shapes and estimates for a fixed input", EstimateScript()));
            return new TestSuiteDescriptor(suite, "T-RPS Count-min over RESP (T-CMS-19 to 24)", cases);
        }

        /// <summary>
        /// The Top-K suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor TopK()
        {
            const string suite = "RespTopK";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 17;
            AddCaptured(cases, suite, "TPK", ref n, 1);
            cases.Add(Keyspace(suite, "TPK", ref n, "TopK-TYPE",
                new string[] { "TOPK.RESERVE {k} 3 8 5 0.9", "TOPK.ADD {k} a b a c" },
                new string[] { "TOPK.QUERY {k} a z", "TOPK.COUNT {k} a z", "TOPK.LIST {k}", "TOPK.LIST {k} WITHCOUNT", "TOPK.INFO {k}" },
                new string[] { "TOPK.INCRBY {k} b 4" }));
            cases.Add(Table(suite, "TPK", ref n, "bf", DataTypeFamilyEnum.TopK));
            cases.Add(Script(suite, "TPK", ref n, "Expelled items, collisions at decay 1 (Redis draws a random seed per command, so other decays are not deterministic), INCRBY, and LIST", HeavyKeeperScript()));
            cases.Add(Script(suite, "TPK", ref n, "Argument and type errors and missing keys", @"
TOPK.RESERVE {p}r
TOPK.RESERVE {p}r 0
TOPK.RESERVE {p}r x
TOPK.RESERVE {p}r 3 0 5 0.9
TOPK.RESERVE {p}r 3 8 0 0.9
TOPK.RESERVE {p}r 3 8 5 2
TOPK.RESERVE {p}r 3 8 5
TOPK.RESERVE {p}r 3
TOPK.RESERVE {p}r 3
TOPK.INFO {p}r
TOPK.INCRBY {p}r a 0
TOPK.INCRBY {p}r a -1
TOPK.INCRBY {p}r a 100001
TOPK.INCRBY {p}r a
TOPK.LIST {p}r BOGUS
TOPK.ADD {p}missing a
TOPK.QUERY {p}missing a
TOPK.COUNT {p}missing a
TOPK.LIST {p}missing
TOPK.INFO {p}missing
SET {p}s v
TOPK.ADD {p}s a
TOPK.LIST {p}s
TOPK.RESERVE {p}s 3
BF.ADD {p}r x
"));
            return new TestSuiteDescriptor(suite, "T-RPS Top-K over RESP (T-TPK-17 to 22)", cases);
        }

        /// <summary>
        /// The t-digest suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor TDigest()
        {
            const string suite = "RespTDigest";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 19;
            AddCaptured(cases, suite, "TDG", ref n, 1);
            cases.Add(Keyspace(suite, "TDG", ref n, "TDIS-TYPE",
                new string[] { "TDIGEST.CREATE {k} COMPRESSION 50", "TDIGEST.ADD {k} 1 2 3 4" },
                new string[] { "TDIGEST.MIN {k}", "TDIGEST.MAX {k}", "TDIGEST.QUANTILE {k} 0.5", "TDIGEST.INFO {k}" },
                new string[] { "TDIGEST.ADD {k} 10" }));
            cases.Add(Table(suite, "TDG", ref n, "bf", DataTypeFamilyEnum.TDigest));
            cases.Add(Script(suite, "TDG", ref n, "Quantiles, ranks, CDF, trimmed mean, and merges for a fixed input", DigestScript()));
            cases.Add(Script(suite, "TDG", ref n, "Argument and type errors, empty digests, and missing keys", @"
TDIGEST.CREATE {p}e
TDIGEST.MIN {p}e
TDIGEST.MAX {p}e
TDIGEST.QUANTILE {p}e 0.5
TDIGEST.CDF {p}e 1
TDIGEST.RANK {p}e 1
TDIGEST.REVRANK {p}e 1
TDIGEST.BYRANK {p}e 0
TDIGEST.BYREVRANK {p}e 0
TDIGEST.TRIMMED_MEAN {p}e 0.1 0.9
TDIGEST.INFO {p}e
TDIGEST.CREATE {p}e
TDIGEST.CREATE {p}x COMPRESSION 0
TDIGEST.CREATE {p}x COMPRESSION -1
TDIGEST.CREATE {p}x COMPRESSION x
TDIGEST.CREATE {p}x BOGUS 1
TDIGEST.ADD {p}e x
TDIGEST.ADD {p}e nan
TDIGEST.ADD {p}e inf
TDIGEST.ADD {p}e -inf
TDIGEST.ADD {p}e 1e309
TDIGEST.QUANTILE {p}e 1.5
TDIGEST.QUANTILE {p}e -0.1
TDIGEST.BYRANK {p}e -1
TDIGEST.TRIMMED_MEAN {p}e 0.9 0.1
TDIGEST.TRIMMED_MEAN {p}e 0 2
TDIGEST.MERGE {p}m 0 {p}e
TDIGEST.MERGE {p}m 2 {p}e
TDIGEST.MERGE {p}m 1 {p}missing
TDIGEST.MERGE {p}m 1 {p}e COMPRESSION 0
TDIGEST.MERGE {p}m 1 {p}e BOGUS
TDIGEST.ADD {p}missing 1
TDIGEST.MIN {p}missing
TDIGEST.INFO {p}missing
TDIGEST.RESET {p}missing
SET {p}s v
TDIGEST.ADD {p}s 1
TDIGEST.MIN {p}s
TDIGEST.CREATE {p}s
TDIGEST.MERGE {p}s 1 {p}e
TDIGEST.MERGE {p}m 1 {p}s
"));
            return new TestSuiteDescriptor(suite, "T-RPS t-digest over RESP (T-TDG-19 to 23)", cases);
        }

        #region Private-Methods

        private static void AddCaptured(List<TestCaseDescriptor> cases, string suite, string family, ref int n, int parts)
        {
            List<RedisScript> all = new List<RedisScript>();
            foreach (SketchVectors.VectorScript s in SketchVectors.ForFamily(family)) all.Add(CapturedRedisScripts.Sketch(s));
            int per = (all.Count + parts - 1) / parts;
            for (int p = 0; p < parts; p++)
            {
                List<RedisScript> slice = all.GetRange(p * per, Math.Min(per, all.Count - p * per));
                if (slice.Count == 0) continue;
                string id = Id(family, n++);
                cases.Add(Redis8ParityKit.Scripts(suite, id, "Captured " + family + " scripts live over RESP (" + Names(slice) + ")", slice));
            }
        }

        private static TestCaseDescriptor Keyspace(string suite, string family, ref int n, string typeName, string[] create, string[] read, string[] write)
        {
            string id = Id(family, n++);
            RedisScript script = Redis8ParityKit.Keyspace(id + " keyspace", create, read, write, redisCopies: false);
            return Redis8ParityKit.KeyspaceCase(suite, id, "TYPE, OBJECT, MEMORY USAGE, COPY where Redis refuses it, RENAME, DEL, expiry, WRONGTYPE, and SCAN TYPE " + typeName, script, typeName);
        }

        private static TestCaseDescriptor Table(string suite, string family, ref int n, string module, DataTypeFamilyEnum f)
        {
            string id = Id(family, n++);
            return Redis8ParityKit.Scripts(suite, id, "COMMAND INFO and DOCS, COMMAND LIST, and arity errors for every " + family + " command",
                new RedisScript[] { Redis8ParityKit.CommandTable(id, module, f) });
        }

        private static TestCaseDescriptor Script(string suite, string family, ref int n, string name, string text)
        {
            return Redis8ParityKit.Script(suite, Id(family, n++), name, text);
        }

        private static string Id(string family, int n)
        {
            return "T-" + family + "-" + n.ToString("00", CultureInfo.InvariantCulture);
        }

        private static string Names(List<RedisScript> scripts)
        {
            List<string> ids = new List<string>();
            foreach (RedisScript s in scripts)
            {
                int space = s.Name.IndexOf(' ');
                ids.Add(space > 0 ? s.Name.Substring(0, space) : s.Name);
            }
            return String.Join(", ", ids);
        }

        private static string ScalingScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("BF.RESERVE {p}s 0.01 20 EXPANSION 2");
            for (int batch = 0; batch < 4; batch++)
            {
                sb.Append("BF.MADD {p}s");
                for (int i = 0; i < 25; i++) sb.Append(" m").Append((batch * 25 + i).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine();
                sb.AppendLine("BF.INFO {p}s");
                sb.AppendLine("BF.CARD {p}s");
            }
            sb.AppendLine("BF.RESERVE {p}n 0.01 10 NONSCALING");
            sb.Append("BF.MADD {p}n");
            for (int i = 0; i < 15; i++) sb.Append(" x").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("BF.ADD {p}n late");
            sb.AppendLine("BF.INFO {p}n");
            sb.AppendLine("BF.INSERT {p}i CAPACITY 5 ERROR 0.001 EXPANSION 4 ITEMS a b c d e f g h");
            sb.AppendLine("BF.INFO {p}i");
            sb.AppendLine("BF.SCANDUMP {p}i 0");
            sb.AppendLine("BF.MEXISTS {p}s m0 m50 m99 nope1 nope2 nope3");
            return sb.ToString();
        }

        private static string FillScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("CF.RESERVE {p}c 8 BUCKETSIZE 2 MAXITERATIONS 20 EXPANSION 1");
            for (int i = 0; i < 6; i++) sb.AppendLine("CF.ADD {p}c dup");
            sb.AppendLine("CF.COUNT {p}c dup");
            sb.AppendLine("CF.ADDNX {p}c dup");
            sb.AppendLine("CF.DEL {p}c dup");
            sb.AppendLine("CF.COUNT {p}c dup");
            sb.Append("CF.INSERT {p}c ITEMS");
            for (int i = 0; i < 40; i++) sb.Append(" i").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("CF.INFO {p}c");
            sb.Append("CF.INSERTNX {p}c ITEMS");
            for (int i = 30; i < 70; i++) sb.Append(" i").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("CF.INFO {p}c");
            sb.AppendLine("CF.RESERVE {p}f 4 BUCKETSIZE 1 MAXITERATIONS 1 EXPANSION 0");
            sb.Append("CF.INSERT {p}f ITEMS");
            for (int i = 0; i < 12; i++) sb.Append(" f").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("CF.ADD {p}f overflow");
            sb.AppendLine("CF.INFO {p}f");
            sb.AppendLine("CF.MEXISTS {p}c i0 i35 i69 none");
            sb.AppendLine("CF.SCANDUMP {p}f 0");
            return sb.ToString();
        }

        private static string EstimateScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("CMS.INITBYDIM {p}a 16 3");
            sb.Append("CMS.INCRBY {p}a");
            for (int i = 0; i < 60; i++) sb.Append(" w").Append((i % 37).ToString(CultureInfo.InvariantCulture)).Append(' ').Append((i % 7 + 1).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.Append("CMS.QUERY {p}a");
            for (int i = 0; i < 40; i++) sb.Append(" w").Append(i.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("CMS.INFO {p}a");
            sb.AppendLine("CMS.INITBYPROB {p}b 0.01 0.001");
            sb.AppendLine("CMS.INCRBY {p}b x 1");
            sb.AppendLine("CMS.QUERY {p}b x y");
            sb.AppendLine("CMS.INFO {p}b");
            return sb.ToString();
        }

        private static string HeavyKeeperScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("TOPK.RESERVE {p}t 3 6 4 1");
            for (int round = 0; round < 6; round++)
            {
                sb.Append("TOPK.ADD {p}t");
                for (int i = 0; i < 20; i++) sb.Append(" k").Append(((i * (round + 3)) % 11).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine();
                sb.AppendLine("TOPK.LIST {p}t WITHCOUNT");
            }
            sb.AppendLine("TOPK.INCRBY {p}t k10 50 k9 3");
            sb.AppendLine("TOPK.LIST {p}t");
            sb.AppendLine("TOPK.QUERY {p}t k0 k1 k10 none");
            sb.AppendLine("TOPK.COUNT {p}t k0 k1 k10 none");
            sb.AppendLine("TOPK.INFO {p}t");
            sb.AppendLine("TOPK.RESERVE {p}d 2");
            sb.AppendLine("TOPK.ADD {p}d a a a b b c");
            sb.AppendLine("TOPK.INFO {p}d");
            sb.AppendLine("TOPK.LIST {p}d WITHCOUNT");
            return sb.ToString();
        }

        private static string DigestScript()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("TDIGEST.CREATE {p}d COMPRESSION 100");
            sb.Append("TDIGEST.ADD {p}d");
            for (int i = 1; i <= 200; i++) sb.Append(' ').Append(((i * 37) % 101 + i / 3.0).ToString("R", CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("TDIGEST.QUANTILE {p}d 0 0.01 0.1 0.25 0.5 0.75 0.9 0.99 1");
            sb.AppendLine("TDIGEST.CDF {p}d -1 0 10 50.5 100 1000");
            sb.AppendLine("TDIGEST.RANK {p}d -1 0 10 50.5 100 1000");
            sb.AppendLine("TDIGEST.REVRANK {p}d -1 0 10 50.5 100 1000");
            sb.AppendLine("TDIGEST.BYRANK {p}d 0 1 50 199 200 1000");
            sb.AppendLine("TDIGEST.BYREVRANK {p}d 0 1 50 199 200 1000");
            sb.AppendLine("TDIGEST.MIN {p}d");
            sb.AppendLine("TDIGEST.MAX {p}d");
            sb.AppendLine("TDIGEST.TRIMMED_MEAN {p}d 0 1");
            sb.AppendLine("TDIGEST.TRIMMED_MEAN {p}d 0.1 0.9");
            sb.AppendLine("TDIGEST.TRIMMED_MEAN {p}d 0.5 0.5");
            sb.AppendLine("TDIGEST.INFO {p}d");
            sb.AppendLine("TDIGEST.CREATE {p}e COMPRESSION 20");
            sb.AppendLine("TDIGEST.ADD {p}e 1000 2000 3000");
            sb.AppendLine("TDIGEST.MERGE {p}m 2 {p}d {p}e");
            sb.AppendLine("TDIGEST.INFO {p}m");
            sb.AppendLine("TDIGEST.QUANTILE {p}m 0.5 0.99");
            sb.AppendLine("TDIGEST.MERGE {p}m 1 {p}e");
            sb.AppendLine("TDIGEST.INFO {p}m");
            sb.AppendLine("TDIGEST.MERGE {p}m 1 {p}e COMPRESSION 30 OVERRIDE");
            sb.AppendLine("TDIGEST.INFO {p}m");
            sb.AppendLine("TDIGEST.MAX {p}m");
            sb.AppendLine("TDIGEST.RESET {p}m");
            sb.AppendLine("TDIGEST.INFO {p}m");
            return sb.ToString();
        }

        #endregion
    }
}
