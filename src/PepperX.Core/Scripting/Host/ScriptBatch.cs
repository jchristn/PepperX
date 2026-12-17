namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Functions;

    /// <summary>
    /// The scripts that the commands of one transaction load. The transaction runs its scripts before <c>SCRIPT LOAD</c> stores
    /// anything, so later commands find them here.
    /// </summary>
    internal sealed class ScriptBatch
    {
        #region Internal-Members

        /// <summary>Whether an earlier command flushes the scripts, so only those of this batch exist.</summary>
        internal bool IsFlushed { get; private set; } = false;

        /// <summary>Function libraries with the changes of earlier commands, or null before the first use.</summary>
        internal FunctionCatalog? Functions { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, ScriptDefinition> _Scripts = new Dictionary<string, ScriptDefinition>(StringComparer.Ordinal);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a script.
        /// </summary>
        /// <param name="script">Script.</param>
        internal void Add(ScriptDefinition script)
        {
            ArgumentNullException.ThrowIfNull(script);
            _Scripts[script.Sha] = script;
        }

        /// <summary>
        /// Find a script.
        /// </summary>
        /// <param name="sha">SHA-1, in lowercase hexadecimal.</param>
        /// <returns>The script, or null.</returns>
        internal ScriptDefinition? Find(string sha)
        {
            return _Scripts.GetValueOrDefault(sha);
        }

        /// <summary>
        /// Forget every script, for a <c>SCRIPT FLUSH</c> in the batch.
        /// </summary>
        internal void Flush()
        {
            _Scripts.Clear();
            IsFlushed = true;
        }

        #endregion
    }
}
