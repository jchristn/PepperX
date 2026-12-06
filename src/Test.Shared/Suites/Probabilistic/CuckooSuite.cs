namespace Test.Shared.Suites.Probabilistic
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-CUK: Cuckoo filters (CF.*). Replies, errors, INFO fields, and dumps are compared byte for byte with vectors captured from Redis
    /// 8.12.1 (RESP2 and RESP3), each replayed in Memory style and in Durable style (reload from pages per command).
    /// Envelope, snapshot, and page cases cover the stored forms. Protocol and engine paths wait for M11B-03.
    /// </summary>
    public static class CuckooSuite
    {
        private const string Suite = "Cuckoo";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 1;
            SketchSuiteCases.AddVectorCases(cases, Suite, "CUK", ref n);
            cases.Add(SketchCrossDump.Case(Suite, "CUK", ref n, false));
            SketchSuiteCases.AddEnvelopeCases(cases, Suite, "CUK", ref n, new string[][]
            {
                new[] { "CF.RESERVE", "k", "32", "BUCKETSIZE", "2", "EXPANSION", "2" },
                new[] { "CF.INSERT", "k", "ITEMS", "m0", "m1", "m2", "m3", "m4", "m5", "m6", "m7", "m8", "m9", "m10", "m11", "m12", "m13", "m14", "m15", "m16", "m17", "m18", "m19", "m20", "m21", "m22", "m23", "m24", "m25", "m26", "m27", "m28", "m29", "m30", "m31", "m32", "m33", "m34", "m35", "m36", "m37", "m38", "m39", "m40", "m41", "m42", "m43", "m44", "m45", "m46", "m47", "m48", "m49", "m50", "m51", "m52", "m53", "m54", "m55", "m56", "m57", "m58", "m59", "m60", "m61", "m62", "m63", "m64", "m65", "m66", "m67", "m68", "m69", "m70", "m71", "m72", "m73", "m74", "m75", "m76", "m77", "m78", "m79", "m80", "m81", "m82", "m83", "m84", "m85", "m86", "m87", "m88", "m89" },
                new[] { "CF.DEL", "k", "m3" },
                new[] { "CF.DEL", "k", "m4" }
            });
            SketchSuiteCases.AddDirtyPageCase(cases, Suite, "CUK", ref n, new[] { "CF.RESERVE", "k", "4000000" }, new[] { "CF.ADD", "k", "one" }, 21);
            SketchSuiteCases.AddSkips(cases, Suite, "CUK", ref n, new string[]
            {
                "TYPE reports MBbloomCF over RESP",
                "Commands over RESP, REST, WebSocket, and MCP reach the Cuckoo engine",
                "Durable: sketch_meta and sketch_pages rows written with dirty pages only",
                "MULTI/EXEC and keyspace notifications for CF writes",
                "Memory accounting charges allocated bytes + 128 and releases on DEL",
                "CF.COMPACT runs under the key lock without blocking other keys"
            });
            return new TestSuiteDescriptor(Suite, "T-CUK: Cuckoo filters (CF.*)", cases);
        }
    }
}
