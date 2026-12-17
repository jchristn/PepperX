namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The <c>Scripting</c> block of the settings response: whether Lua scripts and functions run, where, and their limits.
    /// </summary>
    public class ScriptingSettings
    {
        #region Public-Members

        /// <summary>Whether the node runs scripts and functions at all (next start).</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>Milliseconds after which other clients get <c>BUSY</c> while a script runs, as Redis <c>busy-reply-threshold</c>; 0 never.</summary>
        public int BusyReplyThresholdMs { get; set; } = 0;

        /// <summary>Longest run of one script in milliseconds; 0 means no limit.</summary>
        public int MaxDurationMs { get; set; } = 0;

        /// <summary>Memory one script may use in bytes.</summary>
        public long MaxMemoryBytes { get; set; } = 0;

        /// <summary>Memory all running scripts may use together in bytes (next start).</summary>
        public long MaxTotalMemoryBytes { get; set; } = 0;

        /// <summary>Scripts that run at the same time; 0 means the processor count.</summary>
        public int MaxConcurrent { get; set; } = 0;

        /// <summary>Commands one script may call.</summary>
        public int MaxCommandsPerScript { get; set; } = 0;

        /// <summary>Largest script source in bytes.</summary>
        public int MaxScriptBytes { get; set; } = 0;

        /// <summary>Deepest nesting of a script's reply.</summary>
        public int MaxReplyDepth { get; set; } = 0;

        /// <summary>Scripts kept per container group for <c>EVALSHA</c>.</summary>
        public int MaxCachedScripts { get; set; } = 0;

        /// <summary>Memory for compiled scripts and libraries in bytes.</summary>
        public long MaxCacheBytes { get; set; } = 0;

        /// <summary>Whether scripts run over REST and WebSockets.</summary>
        public bool AllowOnCommandInterface { get; set; } = false;

        /// <summary>Whether scripts run over MCP.</summary>
        public bool AllowOnMcp { get; set; } = false;

        /// <summary>Whether scripts that use only their declared keys run side by side in Memory mode.</summary>
        public bool SharedPathEnabled { get; set; } = false;

        /// <summary>Directory of function libraries a Memory-mode node loads at start; empty for none. Read-only here: it is set in the
        /// settings file or the environment.</summary>
        public string FunctionDirectory { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public ScriptingSettings()
        {
        }

        #endregion
    }
}
