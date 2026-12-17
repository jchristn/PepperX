namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The right to run scripts, one at a time, until disposed.
    /// </summary>
    internal sealed class ScriptSlot : IDisposable
    {
        #region Private-Members

        private Func<CancellationToken, Task<ScriptSlot>>? _Enter;
        private Action? _Release;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="release">Gives the slot back.</param>
        /// <param name="enter">Takes another place like this one, or null when that is not possible.</param>
        internal ScriptSlot(Action release, Func<CancellationToken, Task<ScriptSlot>>? enter = null)
        {
            _Enter = enter;
            _Release = release ?? throw new ArgumentNullException(nameof(release));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void Dispose()
        {
            Interlocked.Exchange(ref _Release, null)?.Invoke();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Give up the place while the caller waits for something else, and queue for one again. The caller must hold no lock, because
        /// scripts that have a place can wait for it. It comes before callers that arrived after it, and all its time in the queue counts
        /// toward one limit.
        /// </summary>
        /// <param name="wait">What to wait for.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="Exceptions.ScriptBusyException">No place became free again in time.</exception>
        internal async Task LeaveWhileAsync(Func<Task> wait, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(wait);
            if (_Enter != null) Dispose();
            await wait().ConfigureAwait(false);
            if (_Enter == null) return;
            ScriptSlot place = await _Enter(token).ConfigureAwait(false);
            _Enter = place._Enter;
            _Release = Interlocked.Exchange(ref place._Release, null);
        }

        #endregion
    }
}
