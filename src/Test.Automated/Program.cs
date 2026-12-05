namespace Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Test.Shared;
    using Touchstone.Cli;
    using Touchstone.Core;

    /// <summary>
    /// Console test runner for the PepperX shared test suites.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Main entry point. Pass <c>--results &lt;path&gt;</c> to export JSON results, and
        /// <c>--suite &lt;id&gt;</c> (repeatable) to run only the named suites.
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>Exit code: 0 when all tests pass, 1 when any test fails.</returns>
        public static async Task<int> Main(string[] args)
        {
            string? resultsPath = null;
            HashSet<string> only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--results" && i + 1 < args.Length)
                {
                    resultsPath = args[++i];
                }
                else if (args[i] == "--suite" && i + 1 < args.Length)
                {
                    only.Add(args[++i]);
                }
            }

            IReadOnlyList<TestSuiteDescriptor> suites = PepperXSuites.All;
            if (only.Count > 0)
            {
                List<TestSuiteDescriptor> selected = new List<TestSuiteDescriptor>();
                foreach (TestSuiteDescriptor suite in suites)
                {
                    if (only.Contains(suite.SuiteId)) selected.Add(suite);
                }
                suites = selected;
            }

            return await ConsoleRunner.RunAsync(suites, resultsPath: resultsPath).ConfigureAwait(false);
        }
    }
}
