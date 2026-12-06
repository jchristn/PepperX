namespace Test.Xunit
{
    using System.Threading.Tasks;
    using Test.Shared;
    using Touchstone.Xunit2Adapter;
    using global::Xunit.Abstractions;

    /// <summary>
    /// Runs each PepperX descriptor as an individual xUnit theory row. xUnit v2 cannot skip a row at run time,
    /// so a skipped descriptor passes and writes its skip reason to the test output.
    /// </summary>
    public sealed class PepperXTheoryTests
    {
        private readonly ITestOutputHelper _Output;

        /// <summary>
        /// Instantiate the theory test class.
        /// </summary>
        /// <param name="output">xUnit output helper.</param>
        public PepperXTheoryTests(ITestOutputHelper output)
        {
            _Output = output;
        }

        /// <summary>
        /// Theory data: one row per descriptor.
        /// </summary>
        /// <returns>Theory data.</returns>
        public static TheoryData<TouchstoneXunit2Case> TestCases()
        {
            return TouchstoneXunit2Cases.From<PepperXSuiteProvider>();
        }

        /// <summary>
        /// Execute a single descriptor.
        /// </summary>
        /// <param name="testCase">Descriptor to run.</param>
        /// <returns>Task.</returns>
        [Theory]
        [MemberData(nameof(TestCases))]
        public Task RunTest(TouchstoneXunit2Case testCase)
        {
            return TouchstoneXunit2.ExecuteAsync(testCase, _Output);
        }
    }
}
