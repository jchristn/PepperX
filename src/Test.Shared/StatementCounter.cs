namespace Test.Shared
{
    using System;
    using System.Diagnostics;
    using System.Threading;

    /// <summary>
    /// Counts the PostgreSQL round trips made under the current activity, through the driver's own tracing: one span for
    /// each command or batch executed, and how many of them were in flight at once. Concurrent work outside the activity is not
    /// counted.
    /// </summary>
    public sealed class StatementCounter : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Round trips counted so far.
        /// </summary>
        public int Count => Volatile.Read(ref _Count);

        /// <summary>
        /// The most round trips that were in flight at the same time, on any connections.
        /// </summary>
        public int MaxInFlight => Volatile.Read(ref _MaxInFlight);

        #endregion

        #region Private-Members

        private readonly Activity _Root;
        private readonly ActivityListener _Listener;
        private int _Count = 0;
        private int _InFlight = 0;
        private int _MaxInFlight = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start counting.
        /// </summary>
        /// <param name="everything">Count what the whole process sends, as a server does on tasks of its own, and not only what is sent
        /// under the current activity.</param>
        public StatementCounter(bool everything = false)
        {
            _Root = new Activity("statement-counter");
            _Root.SetIdFormat(ActivityIdFormat.W3C);
            _Root.Start();
            ActivityTraceId trace = _Root.TraceId;
            _Listener = new ActivityListener
            {
                ShouldListenTo = source => String.Equals(source.Name, "Npgsql", StringComparison.Ordinal),
                Sample = (ref ActivityCreationOptions<ActivityContext> options) => everything || options.Parent.TraceId == trace ? ActivitySamplingResult.PropagationData : ActivitySamplingResult.None,
                ActivityStarted = _ =>
                {
                    Interlocked.Increment(ref _Count);
                    int now = Interlocked.Increment(ref _InFlight);
                    int seen = Volatile.Read(ref _MaxInFlight);
                    while (now > seen && Interlocked.CompareExchange(ref _MaxInFlight, now, seen) != seen) seen = Volatile.Read(ref _MaxInFlight);
                },
                ActivityStopped = _ => Interlocked.Decrement(ref _InFlight)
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
