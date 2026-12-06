namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: VectorSets.
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-VectorSets

        private static void AddVectorSetModuleCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Skipped("T-RDB-60-08", "vector set module value decodes and encodes byte-identical to Redis", "Needs the vector set module codec (M11F-01)"));
        }

        #endregion
    }
}
