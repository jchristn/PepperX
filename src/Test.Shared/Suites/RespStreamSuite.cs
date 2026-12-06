namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// Placeholder.
    /// </summary>
    public static class RespStreamSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor("RespStream", "RespStreamSuite", new List<TestCaseDescriptor>());
        }
    }
}
