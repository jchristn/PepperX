namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// One call of a script. The engine that isolates the script makes it.
    /// </summary>
    internal sealed class ScriptRunRequest
    {
        #region Internal-Members

        /// <summary>The script.</summary>
        internal ScriptDefinition Script { get; }

        /// <summary>Runs the script's commands inside its isolation.</summary>
        internal IDataTypeEngine Engine { get; }

        /// <summary>The caller's context. The host works on a copy, so <c>SELECT</c> in a script does not move the caller.</summary>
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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="script">Script.</param>
        /// <param name="engine">Engine.</param>
        /// <param name="context">The caller's context.</param>
        internal ScriptRunRequest(ScriptDefinition script, IDataTypeEngine engine, DataTypeContext context)
        {
            Script = script ?? throw new ArgumentNullException(nameof(script));
            Engine = engine ?? throw new ArgumentNullException(nameof(engine));
            Context = context ?? throw new ArgumentNullException(nameof(context));
        }

        #endregion
    }
}
