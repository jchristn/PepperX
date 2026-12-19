namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The commands refused to the scripts of one connection since someone last asked, for <c>PEPPERX.SCRIPTDENIALS</c>. A script
    /// can hide a refusal from its caller with <c>pcall</c>, but not from here. Thread-safe.
    /// </summary>
    internal sealed class ScriptDenials
    {
        #region Internal-Members

        /// <summary>Most different refusals kept. Later ones are only counted.</summary>
        internal const int Max = 32;

        /// <summary>Command name of the last entry, which has the number of the refusals that were only counted.</summary>
        internal const string NotListed = "*";

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private List<ScriptDenial> _Denials = new List<ScriptDenial>();
        private long _NotListed = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count a refusal.
        /// </summary>
        /// <param name="command">Command name.</param>
        /// <param name="script">SHA-1 or function name.</param>
        /// <param name="count">How often it happened.</param>
        internal void Add(string command, string script, long count = 1)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(script);
            lock (_Sync)
            {
                foreach (ScriptDenial denial in _Denials)
                {
                    if (denial.Command != command || denial.Script != script) continue;
                    denial.Count += count;
                    return;
                }
                if (_Denials.Count < Max) _Denials.Add(new ScriptDenial(command, script) { Count = count });
                else _NotListed += count;
            }
        }

        /// <summary>
        /// Count refusals that were too many to keep one by one.
        /// </summary>
        /// <param name="count">How many.</param>
        internal void AddNotListed(long count)
        {
            lock (_Sync) _NotListed += count;
        }

        /// <summary>
        /// The refusals so far. They are forgotten here.
        /// </summary>
        /// <returns>Refusals, oldest first; then one entry for <see cref="NotListed"/>, if there are any.</returns>
        internal List<ScriptDenial> Take()
        {
            lock (_Sync)
            {
                List<ScriptDenial> taken = _Denials;
                _Denials = new List<ScriptDenial>();
                if (_NotListed > 0) taken.Add(new ScriptDenial(NotListed, String.Empty) { Count = _NotListed });
                _NotListed = 0;
                return taken;
            }
        }

        #endregion
    }
}
