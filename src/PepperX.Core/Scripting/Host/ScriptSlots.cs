namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Limits how many scripts run at once on a node. A script waits for a slot before it takes any lock or connection.
    /// Thread-safe.
    /// </summary>
    public sealed class ScriptSlots
    {
        #region Public-Members

        /// <summary>
        /// The most scripts that run at once. Clamped to the range 1 to <see cref="Ceiling"/>. Scripts already running or
        /// waiting when it changes keep the old limit.
        /// </summary>
        public int Limit
        {
            get
            {
                return _Limit;
            }
            set
            {
                lock (_Sync)
                {
                    _Limit = Math.Clamp(value, 1, Ceiling);
                    _Semaphore = new SemaphoreSlim(_Limit, _Limit);
                }
            }
        }

        /// <summary>
        /// The highest limit allowed.
        /// </summary>
        public int Ceiling { get; }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private volatile SemaphoreSlim _Semaphore;
        private volatile int _Limit;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="limit">Most scripts at once.</param>
        /// <param name="ceiling">Highest limit allowed (at least 1).</param>
        public ScriptSlots(int limit, int ceiling)
        {
            Ceiling = Math.Max(1, ceiling);
            _Limit = Math.Clamp(limit, 1, Ceiling);
            _Semaphore = new SemaphoreSlim(_Limit, _Limit);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run something in a slot, waiting for one first.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="work">Work.</param>
        /// <param name="token">Cancellation token for the wait.</param>
        /// <returns>Result.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="work"/> is null.</exception>
        public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken token = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            return await RunAsync(_ => work(), token).ConfigureAwait(false);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run something in a slot that it may give back before it ends.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="work">Work. It gets an action that gives the slot back.</param>
        /// <param name="token">Cancellation token for the wait.</param>
        /// <returns>Result.</returns>
        internal async Task<T> RunAsync<T>(Func<Action, Task<T>> work, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(work);
            SemaphoreSlim slots = _Semaphore;
            await slots.WaitAsync(token).ConfigureAwait(false);
            using ScriptSlot slot = new ScriptSlot(() => slots.Release());
            return await work(slot.Dispose).ConfigureAwait(false);
        }

        #endregion
    }
}
