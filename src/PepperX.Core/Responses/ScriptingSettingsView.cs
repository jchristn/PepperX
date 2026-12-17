namespace PepperX.Core.Responses
{
    using System;
    using PepperX.Core.Settings;

    /// <summary>
    /// The <c>Resp.Scripting</c> block of <c>GET /v1.0/admin/settings</c>: Lua scripts and functions.
    /// </summary>
    public class ScriptingSettingsView
    {
        #region Public-Members

        /// <summary>
        /// <c>Resp.Scripting.Enabled</c>: whether scripts may run. Needs a restart.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// <c>Resp.Scripting.BusyReplyThresholdMs</c>: milliseconds before other callers stop waiting for a script; 0 for never. Live.
        /// </summary>
        public int BusyReplyThresholdMs { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxDurationMs</c>: longest time of one script, in milliseconds; 0 for no limit. Live.
        /// </summary>
        public int MaxDurationMs { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxMemoryBytes</c>: memory of one script. Live.
        /// </summary>
        public long MaxMemoryBytes { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxTotalMemoryBytes</c>: memory of all scripts on the node; at least <see cref="MaxMemoryBytes"/>. Needs a restart.
        /// </summary>
        public long MaxTotalMemoryBytes { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxConcurrent</c>: scripts that may run at once; 0 for one for each processor. Live.
        /// </summary>
        public int MaxConcurrent { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxCommandsPerScript</c>: commands that one script may call. Live.
        /// </summary>
        public int MaxCommandsPerScript { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxScriptBytes</c>: largest script source. Live.
        /// </summary>
        public int MaxScriptBytes { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxReplyDepth</c>: deepest nesting of a script's reply. Live.
        /// </summary>
        public int MaxReplyDepth { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxCachedScripts</c>: <c>EVAL</c> scripts to keep. Live.
        /// </summary>
        public int MaxCachedScripts { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.MaxCacheBytes</c>: bytes of scripts to keep, and again of function libraries; at least <see cref="MaxScriptBytes"/>. Live.
        /// </summary>
        public long MaxCacheBytes { get; set; } = 0;

        /// <summary>
        /// <c>Resp.Scripting.AllowOnCommandInterface</c>: whether REST and WebSockets may send scripts. Live.
        /// </summary>
        public bool AllowOnCommandInterface { get; set; } = false;

        /// <summary>
        /// <c>Resp.Scripting.AllowOnMcp</c>: whether MCP may send scripts. Live.
        /// </summary>
        public bool AllowOnMcp { get; set; } = false;

        /// <summary>
        /// <c>Resp.Scripting.SharedPathEnabled</c>: whether scripts that use only their declared keys run side by side in Memory mode. Live.
        /// </summary>
        public bool SharedPathEnabled { get; set; } = false;

        /// <summary>
        /// <c>Resp.Scripting.FunctionDirectory</c>: Memory mode only: directory whose <c>.lua</c> files are loaded at the start. Set it in the settings file or with <c>PEPPERX_RESP_SCRIPTING_FUNCTION_DIRECTORY</c>. Needs a restart.
        /// </summary>
        public string FunctionDirectory { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptingSettingsView()
        {
        }

        /// <summary>
        /// Build from scripting settings.
        /// </summary>
        /// <param name="scripting">Scripting settings.</param>
        /// <returns>View.</returns>
        public static ScriptingSettingsView FromSettings(ScriptingSettings scripting)
        {
            if (scripting == null) return new ScriptingSettingsView();
            return new ScriptingSettingsView
            {
                Enabled = scripting.Enabled,
                BusyReplyThresholdMs = scripting.BusyReplyThresholdMs,
                MaxDurationMs = scripting.MaxDurationMs,
                MaxMemoryBytes = scripting.MaxMemoryBytes,
                MaxTotalMemoryBytes = scripting.MaxTotalMemoryBytes,
                MaxConcurrent = scripting.MaxConcurrent,
                MaxCommandsPerScript = scripting.MaxCommandsPerScript,
                MaxScriptBytes = scripting.MaxScriptBytes,
                MaxReplyDepth = scripting.MaxReplyDepth,
                MaxCachedScripts = scripting.MaxCachedScripts,
                MaxCacheBytes = scripting.MaxCacheBytes,
                AllowOnCommandInterface = scripting.AllowOnCommandInterface,
                AllowOnMcp = scripting.AllowOnMcp,
                SharedPathEnabled = scripting.SharedPathEnabled,
                FunctionDirectory = scripting.FunctionDirectory
            };
        }

        #endregion
    }
}
