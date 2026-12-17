namespace PepperX.Core.Scripting.Host
{
    using System.Collections.Generic;

    /// <summary>
    /// The JSON argument of <c>PEPPERX.SCRIPTCONTEXT</c>, before <see cref="ScriptContext"/> checks it.
    /// </summary>
    internal sealed class ScriptContextDocument
    {
        #region Public-Members

        /// <summary>
        /// Script scope. Required; empty for the server's own.
        /// </summary>
        public string? Scope { get; set; } = null;

        /// <summary>
        /// What to put before the channel names of <c>PUBLISH</c> and <c>SPUBLISH</c>, or null for nothing.
        /// </summary>
        public string? ChannelPrefix { get; set; } = null;

        /// <summary>
        /// The only containers that scripts may use. Required unless <see cref="AnyDatabase"/> is set.
        /// </summary>
        public List<ScriptContextContainer?>? Containers { get; set; } = null;

        /// <summary>
        /// Lists of command names. Containers refer to them by position, because many share one. Required.
        /// </summary>
        public List<List<string?>?>? CommandSets { get; set; } = null;

        /// <summary>
        /// Position of the commands for every database of the server, instead of <see cref="Containers"/>, or null.
        /// </summary>
        public int? AnyDatabase { get; set; } = null;

        /// <summary>
        /// Whether <c>MOVE</c> and <c>COPY ... DB</c> may be used.
        /// </summary>
        public bool AllowCrossDatabase { get; set; } = false;

        /// <summary>
        /// Whether <c>redis.log</c> writes to the server's log.
        /// </summary>
        public bool AllowLog { get; set; } = false;

        /// <summary>
        /// Longest time a script may run, in milliseconds, or 0 for the server's limit.
        /// </summary>
        public int MaxDurationMs { get; set; } = 0;

        /// <summary>
        /// Most scripts of the scope at once on this node, or 0 for the server's limit.
        /// </summary>
        public int MaxConcurrent { get; set; } = 0;

        #endregion
    }
}
