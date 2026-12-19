namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// One call of a script.
    /// </summary>
    internal sealed class ScriptCall
    {
        #region Internal-Members

        /// <summary>The script.</summary>
        internal ScriptDefinition Script { get; }

        /// <summary>The caller's context. The engine works on a copy, so <c>SELECT</c> in a script does not move the caller.</summary>
        internal DataTypeContext Context { get; }

        /// <summary>Value of <c>KEYS</c>.</summary>
        internal IReadOnlyList<byte[]> Keys { get; set; } = Array.Empty<byte[]>();

        /// <summary>Value of <c>ARGV</c>.</summary>
        internal IReadOnlyList<byte[]> Arguments { get; set; } = Array.Empty<byte[]>();

        /// <summary>Whether the caller used a read-only command, such as <c>EVAL_RO</c>.</summary>
        internal bool ReadOnly { get; set; } = false;

        /// <summary>Limits.</summary>
        internal ScriptLimits Limits { get; set; } = new ScriptLimits();

        /// <summary>Further rules for commands, or null.</summary>
        internal IScriptCommandPolicy? Policy { get; set; } = null;

        /// <summary>Stops the script from outside, or null when nothing can.</summary>
        internal ScriptControl? Control { get; set; } = null;

        /// <summary>
        /// Whether the script is part of a transaction. Where the engine can undo writes, a script that is stopped then undoes the
        /// whole transaction.
        /// </summary>
        internal bool InTransaction { get; set; } = false;

        /// <summary>
        /// Whether the script may run beside other operations of its database when <see cref="CompiledScript.ExclusiveReason"/> is null.
        /// </summary>
        internal bool IsShared { get; set; } = true;

        /// <summary>
        /// After the script ran: why it ran alone although <see cref="IsShared"/> is set, or null.
        /// </summary>
        internal string? ExclusiveReason { get; set; } = null;

        /// <summary>
        /// The caller's place among the scripts that run, or null inside a transaction, which has its own.
        /// </summary>
        internal ScriptSlot? Slot { get; set; } = null;

        /// <summary>
        /// Collects what others see of the script besides its writes, or null when that is shown at once. The caller shows it.
        /// </summary>
        internal ScriptEffects? Effects { get; set; } = null;

        /// <summary>
        /// Whether a Durable mode engine runs the call. The host sets it.
        /// </summary>
        internal bool IsDurable { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="script">Script.</param>
        /// <param name="context">The caller's context.</param>
        internal ScriptCall(ScriptDefinition script, DataTypeContext context)
        {
            Script = script ?? throw new ArgumentNullException(nameof(script));
            Context = context ?? throw new ArgumentNullException(nameof(context));
        }

        #endregion
    }
}
