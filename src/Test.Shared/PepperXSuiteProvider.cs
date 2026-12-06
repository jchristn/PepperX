namespace Test.Shared
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// Supplies <see cref="PepperXSuites.All"/> to hosts that rebuild cases by type, such as the xUnit adapter.
    /// </summary>
    public sealed class PepperXSuiteProvider : ITestSuiteProvider
    {
        /// <summary>
        /// All registered suites.
        /// </summary>
        public IReadOnlyList<TestSuiteDescriptor> Suites
        {
            get { return PepperXSuites.All; }
        }
    }
}
