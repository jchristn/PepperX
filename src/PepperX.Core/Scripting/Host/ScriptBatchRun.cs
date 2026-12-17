namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// A Durable transaction with scripts, over all its attempts: what stops it while none of its scripts runs. It can be killed until
    /// its commit. The time limit of its scripts ends its waits for locks, but not the other commands. Thread-safe.
    /// </summary>
    internal sealed class ScriptBatchRun : IDisposable
    {
        #region Internal-Members

        /// <summary>The caller's token. Scripts get it, because their own limits say more precisely why they ended.</summary>
        internal CancellationToken Caller { get; }

        /// <summary>Canceled by a kill and by the caller.</summary>
        internal CancellationToken Token => _Killed.Token;

        /// <summary>Canceled as <see cref="Token"/>, and when the scripts have used all their time. For waits.</summary>
        internal CancellationToken WaitToken => _Late.Token;

        /// <summary>Whether one of the scripts was killed.</summary>
        internal bool IsKilled
        {
            get
            {
                foreach (ScriptControl control in _Controls)
                {
                    if (control.IsKilled) return true;
                }
                return false;
            }
        }

        /// <summary>What others see of the last attempt's scripts.</summary>
        internal ScriptEffects Effects { get; } = new ScriptEffects();

        #endregion

        #region Private-Members

        private readonly IReadOnlyList<ScriptControl> _Controls;
        private readonly CancellationTokenSource _Killed;
        private readonly CancellationTokenSource _Late;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. The time starts to run.
        /// </summary>
        /// <param name="controls">One for each script.</param>
        /// <param name="limit">Time for all scripts together, or <see cref="TimeSpan.MaxValue"/>.</param>
        /// <param name="token">The caller's token.</param>
        internal ScriptBatchRun(IReadOnlyList<ScriptControl> controls, TimeSpan limit, CancellationToken token)
        {
            _Controls = controls ?? throw new ArgumentNullException(nameof(controls));
            Caller = token;
            _Killed = CancellationTokenSource.CreateLinkedTokenSource(token);
            _Late = CancellationTokenSource.CreateLinkedTokenSource(_Killed.Token);
            if (limit != TimeSpan.MaxValue) _Late.CancelAfter(limit);
            foreach (ScriptControl control in _Controls) control.Begin(() => _ = _Killed.CancelAsync());
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public void Dispose()
        {
            // No kill comes after this, so none meets a disposed source.
            foreach (ScriptControl control in _Controls) control.End();
            _Late.Dispose();
            _Killed.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The transaction is about to commit.
        /// </summary>
        /// <returns>False when one of its scripts was killed, so it must be undone.</returns>
        internal bool TryCommit()
        {
            foreach (ScriptControl control in _Controls)
            {
                if (!control.TryCommit()) return false;
            }
            return true;
        }

        /// <summary>
        /// The commit failed, and the transaction is undone. It can be killed again.
        /// </summary>
        internal void CommitFailed()
        {
            foreach (ScriptControl control in _Controls) control.CommitFailed();
        }

        #endregion
    }
}
