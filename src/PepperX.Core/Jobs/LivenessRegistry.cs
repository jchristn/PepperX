namespace PepperX.Core.Jobs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Where a controller's hosted loops that are not jobs (heartbeats, lease renewal, delivery, eviction, flushing) report that
    /// they are alive (archive/FILE_PROTOCOLS_PLAN.md F27). A loop registers once, ticks after each pass, and reports a failed pass; the
    /// registry derives each loop's health from how long ago it ticked against the interval it expects, lists them for the admin
    /// API and dashboard, and reports the seconds since each loop's last tick as the gauge
    /// <c>pepperx.liveness.seconds_since_tick</c>. Thread-safe.
    /// </summary>
    public sealed class LivenessRegistry
    {
        #region Private-Members

        private readonly ConcurrentDictionary<string, LivenessHandle> _Loops = new ConcurrentDictionary<string, LivenessHandle>(StringComparer.Ordinal);
        private readonly TimeProvider _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clock">Clock, or null for the system clock.</param>
        public LivenessRegistry(TimeProvider? clock = null)
        {
            _Clock = clock ?? TimeProvider.System;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register a loop. Registering a name again replaces the earlier registration (a service that restarts its loop).
        /// </summary>
        /// <param name="name">Name, unique on the controller (for example <c>files.handle-lease</c>).</param>
        /// <param name="description">What the loop does.</param>
        /// <param name="expectedInterval">How often the loop expects to tick; zero for one that waits for events.</param>
        /// <returns>The handle the loop ticks through; disposing it marks the loop stopped.</returns>
        public LivenessHandle Register(string name, string description, TimeSpan expectedInterval)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            if (expectedInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(expectedInterval));
            LivenessHandle handle = new LivenessHandle(this, name, description ?? String.Empty, expectedInterval, _Clock);
            _Loops[name] = handle;
            if (expectedInterval > TimeSpan.Zero) JobTelemetry.TrackLoop(name, () => handle.SecondsSinceTick());
            return handle;
        }

        /// <summary>
        /// Register a loop that waits for events (a notification, a queued message) and has no period: it is healthy however long
        /// nothing comes, and degraded from a failure until its next good tick.
        /// </summary>
        /// <param name="name">Name, unique on the controller.</param>
        /// <param name="description">What the loop does.</param>
        /// <returns>The handle the loop ticks through; disposing it marks the loop stopped.</returns>
        public LivenessHandle RegisterWaiting(string name, string description)
        {
            return Register(name, description, TimeSpan.Zero);
        }

        /// <summary>
        /// Every registered loop, by name, as of now.
        /// </summary>
        /// <returns>Loops.</returns>
        public List<LivenessLoop> List()
        {
            List<LivenessLoop> list = new List<LivenessLoop>();
            foreach (LivenessHandle handle in _Loops.Values) list.Add(handle.Snapshot());
            list.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            return list;
        }

        /// <summary>
        /// One loop, as of now.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The loop, or null.</returns>
        public LivenessLoop? Read(string name)
        {
            return _Loops.TryGetValue(name, out LivenessHandle? handle) ? handle.Snapshot() : null;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Forget a stopped loop's gauge (its entry stays listed as stopped until the name registers again).
        /// </summary>
        /// <param name="handle">Handle.</param>
        internal void Stopped(LivenessHandle handle)
        {
            if (_Loops.TryGetValue(handle.Name, out LivenessHandle? current) && ReferenceEquals(current, handle)) JobTelemetry.RemoveLoop(handle.Name);
        }

        #endregion
    }
}
