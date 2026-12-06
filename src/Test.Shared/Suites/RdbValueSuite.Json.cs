namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: Json.
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-Json

        private static void AddJsonModuleCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Skipped("T-RDB-60-01", "JSON module value decodes and encodes byte-identical to Redis", "Needs the JSON module codec (M11F-01)"));
        }

        #endregion
    }
}
