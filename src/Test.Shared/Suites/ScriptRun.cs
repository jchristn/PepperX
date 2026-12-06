namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The replies of one run of the RESP parity script and, per step, how long the run had taken when the
    /// reply arrived (used to bound time-to-live replies under load).
    /// </summary>
    internal sealed class ScriptRun
    {
        public List<string> Replies { get; } = new List<string>();

        public List<TimeSpan> Elapsed { get; } = new List<TimeSpan>();
    }
}
