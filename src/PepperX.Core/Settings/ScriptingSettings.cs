namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// Lua scripts (<c>EVAL</c> and its relatives). Every node of a cluster must use the same values.
    /// </summary>
    public class ScriptingSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether scripts may run. When false, the script commands answer <c>unknown command</c> and are missing from
        /// <c>COMMAND</c>. Read when the node starts. Default: true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// How long a script may run before other callers stop waiting for it, in milliseconds. In Memory mode a command that waits
        /// longer answers <c>BUSY</c>, and <c>SCRIPT KILL</c> stops only scripts that have run longer. A caller waits as long for a free
        /// execution slot. <c>CONFIG SET busy-reply-threshold</c> changes it. Zero means that nobody stops waiting. Minimum: 0.
        /// Default: 5,000.
        /// </summary>
        public int BusyReplyThresholdMs
        {
            get
            {
                return _BusyReplyThresholdMs;
            }
            set
            {
                _BusyReplyThresholdMs = Math.Clamp(value, 0, 2147483647);
            }
        }

        /// <summary>
        /// Longest time a script may run, in milliseconds. Zero means no limit. Range: 0 to 86,400,000. Default: 30,000.
        /// </summary>
        public int MaxDurationMs
        {
            get
            {
                return _MaxDurationMs;
            }
            set
            {
                _MaxDurationMs = Math.Clamp(value, 0, 86400000);
            }
        }

        /// <summary>
        /// Most memory the Lua values of one script may use, in bytes. Range: 1 MiB to 16 GiB. Default: 64 MiB.
        /// </summary>
        public long MaxMemoryBytes
        {
            get
            {
                return _MaxMemoryBytes;
            }
            set
            {
                _MaxMemoryBytes = Math.Clamp(value, 1024L * 1024, 16L * 1024 * 1024 * 1024);
            }
        }

        /// <summary>
        /// Most memory the Lua values of all scripts on the node may use, in bytes. A script waits to start until a quarter of
        /// <see cref="MaxMemoryBytes"/> is free. The replies that clients have not read yet may take as much again; over that, the slowest clients are closed.
        /// Range: 1 MiB to 1 TiB. Default: 512 MiB.
        /// </summary>
        public long MaxTotalMemoryBytes
        {
            get
            {
                return _MaxTotalMemoryBytes;
            }
            set
            {
                _MaxTotalMemoryBytes = Math.Clamp(value, 1024L * 1024, 1024L * 1024 * 1024 * 1024);
            }
        }

        /// <summary>
        /// Most scripts that may run at once on the node. Zero means one for each processor. Range: 0 to 4,096. Default: 0.
        /// </summary>
        public int MaxConcurrent
        {
            get
            {
                return _MaxConcurrent;
            }
            set
            {
                _MaxConcurrent = Math.Clamp(value, 0, 4096);
            }
        }

        /// <summary>
        /// Most commands one script may call. Minimum: 1. Default: 100,000.
        /// </summary>
        public int MaxCommandsPerScript
        {
            get
            {
                return _MaxCommandsPerScript;
            }
            set
            {
                _MaxCommandsPerScript = Math.Clamp(value, 1, 2147483647);
            }
        }

        /// <summary>
        /// Largest script source, in bytes. Range: 1 KiB to 64 MiB. Default: 1 MiB.
        /// </summary>
        public int MaxScriptBytes
        {
            get
            {
                return _MaxScriptBytes;
            }
            set
            {
                _MaxScriptBytes = Math.Clamp(value, 1024, 64 * 1024 * 1024);
            }
        }

        /// <summary>
        /// Deepest nesting of tables in a script's reply. Range: 1 to 512. Default: 128.
        /// </summary>
        public int MaxReplyDepth
        {
            get
            {
                return _MaxReplyDepth;
            }
            set
            {
                _MaxReplyDepth = Math.Clamp(value, 1, 512);
            }
        }

        /// <summary>
        /// Most <c>EVAL</c> scripts to keep for each script scope. The one unused for longest goes first. Scripts from
        /// <c>SCRIPT LOAD</c> do not count and stay until <c>SCRIPT FLUSH</c>. Range: 1 to 100,000. Default: 500.
        /// </summary>
        public int MaxCachedScripts
        {
            get
            {
                return _MaxCachedScripts;
            }
            set
            {
                _MaxCachedScripts = Math.Clamp(value, 1, 100000);
            }
        }

        /// <summary>
        /// Most bytes to keep for each script scope, for scripts and again for function libraries. <c>EVAL</c> scripts are dropped to
        /// stay under it, and <c>SCRIPT LOAD</c> answers an error when loaded scripts alone reach it. Range: 1 MiB to 16 GiB. Default: 64 MiB.
        /// </summary>
        public long MaxCacheBytes
        {
            get
            {
                return _MaxCacheBytes;
            }
            set
            {
                _MaxCacheBytes = Math.Clamp(value, 1024L * 1024, 16L * 1024 * 1024 * 1024);
            }
        }

        /// <summary>
        /// Whether a script that touches only the keys in <c>KEYS</c> runs beside other operations of its database (Memory mode).
        /// PepperX decides that from the script's source. When false, every script holds its whole database while it runs.
        /// Default is false.
        /// </summary>
        public bool SharedPathEnabled { get; set; } = false;

        /// <summary>
        /// Memory mode only: directory whose <c>.lua</c> files are loaded as function libraries when the node starts, since it
        /// keeps none over a restart. The node only reads it. A file that is not a valid library stops the start. Empty for no
        /// directory. Never null. Default: empty.
        /// </summary>
        public string FunctionDirectory
        {
            get
            {
                return _FunctionDirectory;
            }
            set
            {
                _FunctionDirectory = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Whether <c>EVAL</c>, <c>EVALSHA</c>, <c>FCALL</c>, and their read-only forms may be sent over REST (<c>/command</c> and
        /// <c>/transaction</c>) and WebSockets. <c>SCRIPT</c> and <c>FUNCTION</c> stay on RESP. Changes apply to the next request.
        /// Default: false.
        /// </summary>
        public bool AllowOnCommandInterface { get; set; } = false;

        /// <summary>
        /// Whether the same commands may be sent through the MCP tools <c>pepperx_command</c> and <c>pepperx_transaction</c>. An AI
        /// agent can then write and run code against the stored data. Changes apply to the next request. Default: false.
        /// </summary>
        public bool AllowOnMcp { get; set; } = false;

        #endregion

        #region Private-Members

        private string _FunctionDirectory = String.Empty;
        private int _BusyReplyThresholdMs = 5000;
        private int _MaxDurationMs = 30000;
        private long _MaxMemoryBytes = 64L * 1024 * 1024;
        private long _MaxTotalMemoryBytes = 512L * 1024 * 1024;
        private int _MaxConcurrent = 0;
        private int _MaxCommandsPerScript = 100000;
        private int _MaxScriptBytes = 1024 * 1024;
        private int _MaxReplyDepth = 128;
        private int _MaxCachedScripts = 500;
        private long _MaxCacheBytes = 64L * 1024 * 1024;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate scripting settings.
        /// </summary>
        public ScriptingSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report values that contradict each other, naming the field.
        /// </summary>
        /// <param name="field">Field name for the message, for example <c>Resp.Scripting</c>.</param>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(string field, out string? error)
        {
            if (_MaxTotalMemoryBytes < _MaxMemoryBytes)
            {
                error = field + ".MaxTotalMemoryBytes: must be at least MaxMemoryBytes (" + _MaxMemoryBytes + ").";
                return false;
            }

            if (_MaxCacheBytes < _MaxScriptBytes)
            {
                error = field + ".MaxCacheBytes: must be at least MaxScriptBytes (" + _MaxScriptBytes + ").";
                return false;
            }

            error = null;
            return true;
        }

        #endregion
    }
}
