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

        /// <summary>Most different refusals kept. Later ones are dropped.</summary>
        internal const int Max = 32;

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private List<ScriptDenial> _Denials = new List<ScriptDenial>();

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
            }
        }

        /// <summary>
        /// The refusals so far. They are forgotten here.
        /// </summary>
        /// <returns>Refusals, oldest first.</returns>
        internal List<ScriptDenial> Take()
        {
            lock (_Sync)
            {
                List<ScriptDenial> taken = _Denials;
                _Denials = new List<ScriptDenial>();
                return taken;
            }
        }

        #endregion
    }
}
