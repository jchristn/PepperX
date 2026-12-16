namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;

    /// <summary>
    /// The right to run scripts, one at a time, until disposed.
    /// </summary>
    internal sealed class ScriptSlot : IDisposable
    {
        #region Private-Members

        private Action? _Release;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="release">Gives the slot back.</param>
        internal ScriptSlot(Action release)
        {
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
    }
}
