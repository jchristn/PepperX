namespace Test.Automated
{
    using System.Threading.Tasks;
    using Test.Shared;
    using Touchstone.Cli;

    /// <summary>
    /// Console test runner for the PepperX shared test suites.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Main entry point. Touchstone.Cli parses the command line: <c>--suite &lt;ids&gt;</c> runs only the named
        /// suites, <c>--results &lt;path&gt;</c> writes JSON results, and <c>--help</c> lists every option.
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>Exit code: 0 when all tests pass or are skipped, 1 on any failure, 2 when canceled, 3 for bad arguments.</returns>
        public static Task<int> Main(string[] args)
        {
            return ConsoleRunner.RunMainAsync(PepperXSuites.All, args);
        }
    }
}
