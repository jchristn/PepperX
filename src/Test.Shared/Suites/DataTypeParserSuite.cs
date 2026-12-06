namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Test.Shared.Suites.Parsing;
    using Touchstone.Core;

    /// <summary>
    /// T-PRS: the shared data-type command parsers and reply mappers in <c>PepperX.Core.DataTypes</c>. Every family
    /// is checked for Redis's arity and argument errors (exact text, compared with the reference Redis 8.12.1 when it
    /// is running), for the requests it builds, and for its RESP2 and RESP3 reply shapes. Cases live in one file per
    /// family under <c>Suites/Parsing/</c>.
    /// </summary>
    public static class DataTypeParserSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            CommonParserCases.Add(cases);
            StringParserCases.Add(cases);
            BitParserCases.Add(cases);
            HyperLogLogParserCases.Add(cases);
            KeyParserCases.Add(cases);
            HashParserCases.Add(cases);
            ListParserCases.Add(cases);
            SetParserCases.Add(cases);
            SortedSetParserCases.Add(cases);
            GeoParserCases.Add(cases);
            StreamParserCases.Add(cases);
            return new TestSuiteDescriptor(ParserKit.Suite, "Data type parsers and reply mappers (T-PRS)", cases);
        }
    }
}
