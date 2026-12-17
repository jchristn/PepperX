namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What others see of a script besides its writes: statistics and messages in the log. An attempt that is undone and run again must
    /// leave none of it, so it waits here until the last attempt has ended. Not thread-safe: a script runs one command at a time.
    /// </summary>
    internal sealed class ScriptEffects
    {
        #region Private-Members

        private readonly List<Action> _Actions = new List<Action>();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add one.
        /// </summary>
        /// <param name="action">Makes it visible.</param>
        internal void Add(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            _Actions.Add(action);
        }

        /// <summary>
        /// The script runs again from the start: forget what the attempt before did.
        /// </summary>
        internal void Clear()
        {
            _Actions.Clear();
        }

        /// <summary>
        /// No attempt follows: make everything visible, in order.
        /// </summary>
        internal void Show()
        {
            foreach (Action action in _Actions) action();
            _Actions.Clear();
        }

        #endregion
    }
}
