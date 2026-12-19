namespace Test.Shared
{
    using System;
    using System.Threading;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A budget that stops a command at the n-th place where the command may be stopped: by an exception, or by cancelling a token
    /// as the time limit of a script does.
    /// </summary>
    internal sealed class StoppingBudget : CommandBudget
    {
        #region Internal-Members

        /// <summary>
        /// Places passed so far.
        /// </summary>
        internal int Places { get; private set; } = 0;

        /// <summary>
        /// Bytes held.
        /// </summary>
        internal long HeldBytes { get; private set; } = 0;

        #endregion

        #region Protected-Members

        /// <inheritdoc/>
        protected override bool CountsValues => false;

        /// <inheritdoc/>
        protected override bool Deferred => _Deferred;

        /// <inheritdoc/>
        protected override long HeldTotal => HeldBytes;

        #endregion

        #region Private-Members

        private readonly int _StopAt;
        private readonly CancellationTokenSource? _Cancel;
        private bool _Deferred = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="stopAt">Number of the place to stop at, from 1. Zero never stops.</param>
        /// <param name="cancel">What to cancel there, or null to throw.</param>
        internal StoppingBudget(int stopAt, CancellationTokenSource? cancel)
        {
            _StopAt = stopAt;
            _Cancel = cancel;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void Add(long bytes)
        {
            HeldBytes += bytes;
            Pass();
        }

        /// <inheritdoc/>
        protected override void Remove(long bytes)
        {
            HeldBytes -= bytes;
        }

        /// <inheritdoc/>
        protected override void Defer()
        {
            _Deferred = true;
        }

        /// <inheritdoc/>
        protected override void Spend(long units)
        {
            Pass();
        }

        #endregion

        #region Private-Methods

        private void Pass()
        {
            Places++;
            if (Places != _StopAt) return;
            if (_Cancel != null) _Cancel.Cancel();
            else if (!_Deferred) throw new OperationCanceledException("Stopped at place " + _StopAt + ".");
        }

        #endregion
    }
}
