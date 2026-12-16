namespace Test.Shared
{
    using System;
    using System.Diagnostics;
    using System.Threading;

    /// <summary>
    /// Counts the PostgreSQL round trips made under the current activity, through the driver's own tracing: one span for
    /// each command or batch executed. Concurrent work outside the activity is not counted.
    /// </summary>
    public sealed class StatementCounter : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Round trips counted so far.
        /// </summary>
        public int Count => Volatile.Read(ref _Count);

        #endregion

        #region Private-Members

        private readonly Activity _Root;
        private readonly ActivityListener _Listener;
        private int _Count = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start counting.
        /// </summary>
        public StatementCounter()
        {
            _Root = new Activity("statement-counter");
            _Root.SetIdFormat(ActivityIdFormat.W3C);
            _Root.Start();
            ActivityTraceId trace = _Root.TraceId;
            _Listener = new ActivityListener
            {
                ShouldListenTo = source => String.Equals(source.Name, "Npgsql", StringComparison.Ordinal),
                Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.Parent.TraceId == trace ? ActivitySamplingResult.PropagationData : ActivitySamplingResult.None,
                ActivityStarted = _ => Interlocked.Increment(ref _Count)
            };
            ActivitySource.AddActivityListener(_Listener);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop counting.
        /// </summary>
        public void Dispose()
        {
            _Listener.Dispose();
            _Root.Stop();
            _Root.Dispose();
        }

        #endregion
    }
}
