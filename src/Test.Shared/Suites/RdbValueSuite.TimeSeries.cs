namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: TimeSeries.
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-TimeSeries

        private static void AddTimeSeriesModuleCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Skipped("T-RDB-60-07", "time series module value decodes and encodes byte-identical to Redis", "Needs the time series module codec (M11F-01)"));
        }

        #endregion
    }
}
