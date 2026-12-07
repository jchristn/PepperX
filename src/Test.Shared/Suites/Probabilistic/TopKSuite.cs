namespace Test.Shared.Suites.Probabilistic
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-TPK: Top-K (TOPK.*). Replies, errors, INFO fields, and dumps are compared byte for byte with vectors captured from Redis
    /// 8.12.1 (RESP2 and RESP3), each replayed in Memory style and in Durable style (reload from pages per command).
    /// Envelope, snapshot, and page cases cover the stored forms. Engine cases run the family through the real Memory and Durable engines (M11B-03).
    /// </summary>
    public static class TopKSuite
    {
        private const string Suite = "TopK";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            int n = 1;
            SketchSuiteCases.AddVectorCases(cases, Suite, "TPK", ref n);
            SketchSuiteCases.AddEnvelopeCases(cases, Suite, "TPK", ref n, new string[][]
            {
                new[] { "TOPK.RESERVE", "k", "4", "50", "3", "0.9" },
                new[] { "TOPK.ADD", "k", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a0", "a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8", "a0", "a1", "a2", "a3", "a4", "a5" },
                new[] { "TOPK.INCRBY", "k", "big", "40" }
            });
            SketchFamily f = SketchFamily.TopK();
            SketchEngineCases.AddCommon(cases, Suite, f, ref n);
            cases.Add(SketchEngineCases.Both(Suite, f, ref n, "Decay with fingerprint collisions keeps the heavy hitter first and counts bounded (Redis seeds per command)", SketchEngineExtras.TopKDecayAsync));
            SketchEngineCases.AddLater(cases, Suite, f, ref n);
            return new TestSuiteDescriptor(Suite, "T-TPK: Top-K (TOPK.*)", cases);
        }
    }
}
