namespace Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using Test.Shared;
    using Test.Shared.Suites.Warden;
    using Touchstone.Cli;

    /// <summary>
    /// Console test runner for the PepperX shared test suites.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Main entry point. Touchstone.Cli parses the command line: <c>--suite &lt;ids&gt;</c> runs only the named
        /// suites, <c>--results &lt;path&gt;</c> writes JSON results, and <c>--help</c> lists every option. This runner
        /// also takes <c>--provider &lt;sqlite|mysql|postgresql|sqlserver&gt;</c>, removed before Touchstone sees the
        /// arguments, which selects the database Warden's database suites run against (default SQLite).
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>Exit code: 0 when all tests pass or are skipped, 1 on any failure, 2 when canceled, 3 for bad arguments.</returns>
        public static Task<int> Main(string[] args)
        {
            List<string> remaining = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (String.Equals(args[i], "--provider", StringComparison.OrdinalIgnoreCase))
                {
                    DatabaseTypeEnum provider;
                    if (i + 1 >= args.Length || !Enum.TryParse(args[i + 1], true, out provider) || !Enum.IsDefined(typeof(DatabaseTypeEnum), provider))
                    {
                        Console.Error.WriteLine("--provider must be one of: sqlite, mysql, postgresql, sqlserver");
                        return Task.FromResult(3);
                    }

                    WardenTestDatabase.Provider = provider;
                    i++;
                    continue;
                }

                remaining.Add(args[i]);
            }

            return ConsoleRunner.RunMainAsync(PepperXSuites.All, remaining.ToArray());
        }
    }
}
