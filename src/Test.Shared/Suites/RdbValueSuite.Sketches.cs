namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: Sketches.
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-Sketches

        private static void AddSketchModuleCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Skipped("T-RDB-60-02", "Bloom filter module value decodes and encodes byte-identical to Redis", "Needs the Bloom filter module codec (M11F-01)"));
            cases.Add(Skipped("T-RDB-60-03", "Cuckoo filter module value decodes and encodes byte-identical to Redis", "Needs the Cuckoo filter module codec (M11F-01)"));
            cases.Add(Skipped("T-RDB-60-04", "Count-min sketch module value decodes and encodes byte-identical to Redis", "Needs the Count-min sketch module codec (M11F-01)"));
            cases.Add(Skipped("T-RDB-60-05", "Top-K module value decodes and encodes byte-identical to Redis", "Needs the Top-K module codec (M11F-01)"));
            cases.Add(Skipped("T-RDB-60-06", "t-digest module value decodes and encodes byte-identical to Redis", "Needs the t-digest module codec (M11F-01)"));
        }

        #endregion
    }
}
