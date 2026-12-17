namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Scripting;

    /// <summary>
    /// The hold of a script that runs: on the write side of a container's gate, or on the stripes of the keys it declares.
    /// Callers that wait for either find it here and give up with <c>BUSY</c> once it has lasted too long.
    /// </summary>
    public sealed class MemoryScriptHold
    {
        #region Public-Members

        /// <summary>
        /// The script that runs, or null when it belongs to a transaction.
        /// </summary>
        public IScriptSession? Session { get; }

        /// <summary>
        /// Whether a function of a library runs rather than a script.
        /// </summary>
        public bool IsFunction { get; }

        /// <summary>
        /// Time since the hold began. Zero while a script still waits for the stripes of its keys.
        /// </summary>
        public TimeSpan Elapsed
        {
            get
            {
                long started = Interlocked.Read(ref _Started);
                return started == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(started);
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Whether callers no longer wait for this script's stripes.
        /// </summary>
        internal bool IsBusy
        {
            get
            {
                return Volatile.Read(ref _IsBusy);
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private long _Started = Stopwatch.GetTimestamp();
        private bool _IsBusy = false;
        private MemoryLockTable? _Locks = null;
        private int[] _Stripes = Array.Empty<int>();
        private TimeSpan _BusyAfter = TimeSpan.Zero;
        private IReadOnlyList<string> _ContainerIds = Array.Empty<string>();
        private Timer? _Timer = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. The hold begins now.
        /// </summary>
        /// <param name="session">The script, or null.</param>
        public MemoryScriptHold(IScriptSession? session)
        {
            Session = session;
            IsFunction = session is MemoryScriptSession running && running.IsFunction;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Say that the script does not run yet.
        /// </summary>
        internal void Wait()
        {
            Interlocked.Exchange(ref _Started, 0);
        }

        /// <summary>
        /// Begin the hold of stripes that the caller has just taken.
        /// </summary>
        /// <param name="locks">Lock table.</param>
        /// <param name="stripes">Stripes.</param>
        /// <param name="busyAfter">How long others wait for them, or zero for as long as it takes.</param>
        /// <param name="containerIds">Containers that the script uses.</param>
        internal void Begin(MemoryLockTable locks, int[] stripes, TimeSpan busyAfter, IReadOnlyList<string> containerIds)
        {
            _ContainerIds = containerIds ?? throw new ArgumentNullException(nameof(containerIds));
            _Locks = locks ?? throw new ArgumentNullException(nameof(locks));
            _Stripes = stripes ?? throw new ArgumentNullException(nameof(stripes));
            _BusyAfter = busyAfter;
            Interlocked.Exchange(ref _Started, Stopwatch.GetTimestamp());
            foreach (int stripe in stripes) locks.SetHold(stripe, this);
        }

        /// <summary>
        /// The answer for a caller that does not wait longer for a stripe. Containers share the stripes, so the caller may be in
        /// another container than the script.
        /// </summary>
        /// <param name="containerId">The caller's container, or null when it uses several.</param>
        /// <returns>The exception.</returns>
        internal ScriptBusyException Busy(string? containerId)
        {
            bool elsewhere = containerId != null;
            foreach (string id in _ContainerIds) elsewhere = elsewhere && !String.Equals(id, containerId, StringComparison.Ordinal);
            return new ScriptBusyException(IsFunction, elsewhere);
        }

        /// <summary>
        /// End the hold, before the stripes are released.
        /// </summary>
        internal void End()
        {
            MemoryLockTable? locks = _Locks;
            if (locks != null)
            {
                foreach (int stripe in _Stripes) locks.SetHold(stripe, null);
            }

            lock (_Sync)
            {
                _Locks = null;
                _Timer?.Dispose();
                _Timer = null;
            }
        }

        /// <summary>
        /// Someone waits for a stripe of this hold. Only then does a timer run, so a script that nobody waits for pays nothing.
        /// </summary>
        internal void Arm()
        {
            if (_BusyAfter <= TimeSpan.Zero) return;
            lock (_Sync)
            {
                if (_Timer != null || _Locks == null) return;
                TimeSpan left = _BusyAfter - Elapsed;
                _Timer = new Timer(Expire, null, left > TimeSpan.Zero ? left : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            }
        }

        #endregion

        #region Private-Methods

        private void Expire(object? state)
        {
            MemoryLockTable? locks;
            lock (_Sync)
            {
                locks = _Locks;
            }

            if (locks == null) return;
            // First, so that whoever comes now leaves at once, and whoever came before is found below.
            Volatile.Write(ref _IsBusy, true);
            foreach (int stripe in _Stripes) locks.RefuseWaiters(stripe, this);
        }

        #endregion
    }
}
