namespace ScriptMatrix
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;

    /// <summary>
    /// Runs checks, prints one line for each, and counts them.
    /// </summary>
    public sealed class CheckRunner
    {
        /// <summary>
        /// Checks that passed.
        /// </summary>
        public int Passed { get; private set; }

        /// <summary>
        /// Checks that failed.
        /// </summary>
        public int Failed { get; private set; }

        /// <summary>
        /// Run one check. An exception is a failure.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="check">Check.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(string name, Func<Task> check)
        {
            try
            {
                await check().WaitAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
                Passed++;
                Console.WriteLine("  PASS  " + name);
            }
            catch (Exception e)
            {
                Failed++;
                Console.WriteLine("  FAIL  " + name + ": " + e);
            }
        }

        /// <summary>
        /// Fail unless two values are equal.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="expected">Expected value.</param>
        /// <param name="actual">Actual value.</param>
        /// <param name="what">What is compared.</param>
        public static void Same<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException(what + ": expected " + expected + ", got " + actual);
        }
    }
}
