namespace Test.Shared.Suites.Probabilistic
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-CMS: count-min sketches (CMS.*). Replies, errors, INFO fields, and dumps are compared byte for byte with vectors captured from Redis
    /// 8.12.1 (RESP2 and RESP3), each replayed in Memory style and in Durable style (reload from pages per command).
    /// Envelope, snapshot, and page cases cover the stored forms. Protocol and engine paths wait for M11B-03.
    /// </summary>
    public static class CountMinSuite
    {
        private const string Suite = "CountMin";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 1;
            SketchSuiteCases.AddVectorCases(cases, Suite, "CMS", ref n);
            SketchSuiteCases.AddEnvelopeCases(cases, Suite, "CMS", ref n, new string[][]
            {
                new[] { "CMS.INITBYDIM", "k", "300", "5" },
                new[] { "CMS.INCRBY", "k", "w0", "1", "w1", "2", "w2", "3", "w3", "4", "w4", "5", "w5", "6", "w6", "7", "w7", "8", "w8", "9", "w9", "10", "w10", "11", "w11", "12", "w12", "13", "w13", "14", "w14", "15", "w15", "16", "w16", "17", "w17", "18", "w18", "19", "w19", "20", "w20", "21", "w21", "22", "w22", "23", "w23", "24", "w24", "25", "w25", "26", "w26", "27", "w27", "28", "w28", "29", "w29", "30", "w30", "31", "w31", "32", "w32", "33", "w33", "34", "w34", "35", "w35", "36", "w36", "37", "w37", "38", "w38", "39", "w39", "40" }
            });
            SketchSuiteCases.AddDirtyPageCase(cases, Suite, "CMS", ref n, new[] { "CMS.INITBYDIM", "k", "100000", "10" }, new[] { "CMS.INCRBY", "k", "one", "5" }, 10);
            SketchSuiteCases.AddSkips(cases, Suite, "CMS", ref n, new string[]
            {
                "TYPE reports CMSk-TYPE over RESP",
                "Commands over RESP, REST, WebSocket, and MCP reach the count-min engine",
                "Durable: CMS.INCRBY rewrites only the pages of the touched cells",
                "CMS.MERGE locks the destination and every source in key order",
                "Memory accounting charges allocated bytes + 128 and releases on DEL"
            });
            return new TestSuiteDescriptor(Suite, "T-CMS: count-min sketches (CMS.*)", cases);
        }
    }
}
