namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Test.Shared.Suites.Search;
    using Touchstone.Core;

    /// <summary>
    /// T-SRCH: the Query Engine command contract (D32) in <c>PepperX.Core.DataTypes.Search</c>: the <c>FT.*</c>
    /// command table, <see cref="PepperX.Core.DataTypes.Search.SearchCommandParser"/>'s requests and argument errors
    /// (Redis's exact text), and <see cref="PepperX.Core.DataTypes.Search.SearchReplies"/>' RESP2 and RESP3 shapes.
    /// Cases that need an engine are skipped until M11E-02.
    /// </summary>
    public static class SearchCommandSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            SearchParserCases.Add(cases);
            SearchReplyCases.Add(cases);
            return new TestSuiteDescriptor(SearchKit.Suite, "Query Engine command contract (T-SRCH)", cases);
        }
    }
}
