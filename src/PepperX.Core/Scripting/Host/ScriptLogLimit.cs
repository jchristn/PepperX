namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Diagnostics;

    /// <summary>
    /// How much all scripts of a node may write to the log. Thread-safe.
    /// </summary>
    internal sealed class ScriptLogLimit
    {
        #region Internal-Members

        /// <summary>Most messages in one second.</summary>
        internal const int PerSecond = 100;

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private long _Start = 0;
        private int _Written = 0;
        private long _Dropped = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Ask to write one message.
        /// </summary>
        /// <param name="dropped">How many messages were dropped before this one and not reported yet.</param>
        /// <returns>False when the message has to be dropped.</returns>
        internal bool TryWrite(out long dropped)
        {
            lock (_Sync)
            {
                dropped = 0;
                if (_Start == 0 || Stopwatch.GetElapsedTime(_Start) >= TimeSpan.FromSeconds(1))
                {
                    _Start = Stopwatch.GetTimestamp();
                    _Written = 0;
                }
                if (_Written >= PerSecond)
                {
                    _Dropped++;
                    return false;
                }
                _Written++;
                dropped = _Dropped;
                _Dropped = 0;
                return true;
            }
        }

        #endregion
    }
}
