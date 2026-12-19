namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Test.Shared.Suites.Search;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS: the Query Engine (M11E) through the engines and protocols. <see cref="Build"/> is the Durable target
    /// suite: the parity scripts and REST cases on the shared server plus the engine cases, which drive the Memory
    /// engine and two Durable nodes directly. <see cref="BuildProtocol"/> holds the server-level cases only and is
    /// retargeted for Memory. Parity scripts compare replies with the reference Redis 8.12.1 in database 0 (result
    /// order exactly, scores to six significant digits).
    /// </summary>
    public static class SearchEngineSuite
    {
        /// <summary>
        /// Build the suite: server-level cases and engine cases.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = ProtocolCases();
            FtsEngineCases.Add(cases);
            AggregateLoadCases.Add(cases);
            SearchSyncCases.Add(cases);
            SearchSkipScanCases.Add(cases);
            SearchMarkCases.Add(cases);
            FtsLargeCases.Add(cases);
            return new TestSuiteDescriptor(FtsKit.Suite, "Query Engine (T-FTS)", cases);
        }

        /// <summary>
        /// Build the server-level cases only (parity scripts and REST), for retargeting.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor BuildProtocol()
        {
            return new TestSuiteDescriptor(FtsKit.Suite, "Query Engine (T-FTS)", ProtocolCases());
        }

        private static List<TestCaseDescriptor> ProtocolCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string[] script in FtsScripts.All)
            {
                if (script[2].Length == 0) continue;
                cases.Add(FtsParity.Case(script[0], "Redis 8.12.1 parity, RESP2 and RESP3: " + script[1], script[2]));
            }
            cases.Add(FtsParity.Case("T-FTS-P28", "Redis 8.12.1 parity, RESP2 and RESP3: vector KNN and range queries with PARAMS", FtsVectorScripts.Knn()));
            FtsRestCases.Add(cases);
            return cases;
        }
    }
}
