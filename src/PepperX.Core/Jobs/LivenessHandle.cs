namespace PepperX.Core.Jobs
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// A registered loop's link to the <see cref="LivenessRegistry"/> (archive/FILE_PROTOCOLS_PLAN.md F27): <see cref="Tick"/> after each
    /// pass that succeeded, <see cref="Fail"/> after one that did not, dispose when the loop stops. Thread-safe.
    /// </summary>
    public sealed class LivenessHandle : IDisposable
    {
        #region Private-Members

        private const int _StalledIntervals = 3;
        private readonly LivenessRegistry _Registry;
        private readonly TimeProvider _Clock;
        private readonly object _Lock = new object();
        private readonly DateTimeOffset _Registered;
        private TimeSpan _ExpectedInterval;
        private DateTimeOffset? _LastTick = null;
        private long _Ticks = 0;
        private long _Failures = 0;
        private string? _LastError = null;
        private bool _Stopped = false;

        #endregion

        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// What the loop does.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// How often the loop expects to tick; zero when it waits for events. A loop whose setting changes keeps it up to date.
        /// </summary>
        public TimeSpan ExpectedInterval
        {
            get
            {
                lock (_Lock) return _ExpectedInterval;
            }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ExpectedInterval));
                lock (_Lock) _ExpectedInterval = value;
            }
        }

        #endregion

        #region Constructors-and-Factories

        internal LivenessHandle(LivenessRegistry registry, string name, string description, TimeSpan expectedInterval, TimeProvider clock)
        {
            _Registry = registry;
            _Clock = clock;
            Name = name;
            Description = description;
            _ExpectedInterval = expectedInterval;
            _Registered = clock.GetUtcNow();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A pass succeeded.
        /// </summary>
        public void Tick()
        {
            lock (_Lock)
            {
                _LastTick = _Clock.GetUtcNow();
                _Ticks++;
                _LastError = null;
            }
        }

        /// <summary>
        /// A pass failed. The loop still counts as alive (it ran), but degraded until a pass succeeds.
        /// </summary>
        /// <param name="error">What failed.</param>
        public void Fail(string error)
        {
            lock (_Lock)
            {
                _LastTick = _Clock.GetUtcNow();
                _Ticks++;
                _Failures++;
                _LastError = String.IsNullOrEmpty(error) ? "failed" : error;
            }
        }

        /// <summary>
        /// Seconds since the last tick, or since registration when it never ticked.
        /// </summary>
        /// <returns>Seconds.</returns>
        public double SecondsSinceTick()
        {
            lock (_Lock)
            {
                return (_Clock.GetUtcNow() - (_LastTick ?? _Registered)).TotalSeconds;
            }
        }

        /// <summary>
        /// The loop as of now.
        /// </summary>
        /// <returns>Snapshot.</returns>
        public LivenessLoop Snapshot()
        {
            lock (_Lock)
            {
                DateTimeOffset now = _Clock.GetUtcNow();
                TimeSpan since = now - (_LastTick ?? _Registered);
                LivenessStateEnum state;
                if (_Stopped) state = LivenessStateEnum.Stopped;
                else if (_ExpectedInterval > TimeSpan.Zero && since >= _ExpectedInterval * _StalledIntervals) state = LivenessStateEnum.Stalled;
                else if (_LastError != null || (_ExpectedInterval > TimeSpan.Zero && _LastTick.HasValue && since > _ExpectedInterval * 2)) state = LivenessStateEnum.Degraded;
                else state = LivenessStateEnum.Healthy;
                return new LivenessLoop
                {
                    Name = Name,
                    Description = Description,
                    State = state,
                    ExpectedIntervalMs = (long)_ExpectedInterval.TotalMilliseconds,
                    RegisteredUtc = _Registered.UtcDateTime,
                    LastTickUtc = _LastTick?.UtcDateTime,
                    SecondsSinceTick = since.TotalSeconds,
                    Ticks = _Ticks,
                    Failures = _Failures,
                    LastError = _LastError
                };
            }
        }

        /// <summary>
        /// The loop stopped.
        /// </summary>
        public void Dispose()
        {
            lock (_Lock)
            {
                if (_Stopped) return;
                _Stopped = true;
            }
            _Registry.Stopped(this);
        }

        #endregion
    }
}
