namespace Test.Xunit
{
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Test.Shared;
    using Touchstone.Core;
    using Touchstone.Xunit2Adapter;

    /// <summary>
    /// Runs every PepperX descriptor sequentially through the Touchstone executor in one fact.
    /// </summary>
    public sealed class PepperXFactTests : TouchstoneXunit2FactBase
    {
        /// <summary>
        /// Suites under test.
        /// </summary>
        protected override IReadOnlyList<TestSuiteDescriptor> Suites
        {
            get { return PepperXSuites.All; }
        }

        /// <summary>
        /// Execute all suites.
        /// </summary>
        /// <returns>Task.</returns>
        [Fact]
        public async Task RunAll()
        {
            await RunAllAsync();
        }
    }
}
