namespace Test.Shared.Suites.Probabilistic
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-BLM: Bloom filters (BF.*). Replies, errors, INFO fields, and dumps are compared byte for byte with vectors captured from Redis
    /// 8.12.1 (RESP2 and RESP3), each replayed in Memory style and in Durable style (reload from pages per command).
    /// Envelope, snapshot, and page cases cover the stored forms. Protocol and engine paths wait for M11B-03.
    /// </summary>
    public static class BloomSuite
    {
        private const string Suite = "Bloom";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 1;
            SketchSuiteCases.AddVectorCases(cases, Suite, "BLM", ref n);
            cases.Add(SketchCrossDump.Case(Suite, "BLM", ref n, true));
            SketchSuiteCases.AddEnvelopeCases(cases, Suite, "BLM", ref n, new string[][]
            {
                new[] { "BF.RESERVE", "k", "0.01", "20", "EXPANSION", "2" },
                new[] { "BF.MADD", "k", "m0", "m1", "m2", "m3", "m4", "m5", "m6", "m7", "m8", "m9", "m10", "m11", "m12", "m13", "m14", "m15", "m16", "m17", "m18", "m19", "m20", "m21", "m22", "m23", "m24", "m25", "m26", "m27", "m28", "m29", "m30", "m31", "m32", "m33", "m34", "m35", "m36", "m37", "m38", "m39", "m40", "m41", "m42", "m43", "m44", "m45", "m46", "m47", "m48", "m49", "m50", "m51", "m52", "m53", "m54", "m55", "m56", "m57", "m58", "m59", "m60", "m61", "m62", "m63", "m64", "m65", "m66", "m67", "m68", "m69" }
            });
            SketchSuiteCases.AddDirtyPageCase(cases, Suite, "BLM", ref n, new[] { "BF.RESERVE", "k", "0.001", "1000000" }, new[] { "BF.ADD", "k", "one" }, 10);
            SketchSuiteCases.AddSkips(cases, Suite, "BLM", ref n, new string[]
            {
                "TYPE reports MBbloom-- and OBJECT ENCODING over RESP",
                "Commands over RESP, REST, WebSocket, and MCP reach the Bloom engine",
                "Durable: sketch_meta and sketch_pages rows written with dirty pages only",
                "MULTI/EXEC and keyspace notifications for BF writes",
                "Memory accounting charges allocated bytes + 128 and releases on DEL",
                "DUMP/RESTORE and envelope export through the engine"
            });
            return new TestSuiteDescriptor(Suite, "T-BLM: Bloom filters (BF.*)", cases);
        }
    }
}
