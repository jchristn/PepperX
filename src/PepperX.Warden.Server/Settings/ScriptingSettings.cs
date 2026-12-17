namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Lua scripts and functions over the RESP data plane (<c>EVAL</c>, <c>EVALSHA</c>, <c>SCRIPT</c>, <c>FCALL</c>,
    /// <c>FUNCTION</c>). Every change applies to commands that arrive after it.
    /// </summary>
    public class ScriptingSettings
    {
        /// <summary>
        /// Whether Warden accepts script and function commands on the RESP listener. Default false: they are denied to
        /// every caller. The other data-plane surfaces deny them whatever this setting is.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Scripts one tenant may run at the same time on one node. Further scripts wait for their turn on the node.
        /// 0 uses the node's own limit, and a value above the node's limit has no effect. Default 4, minimum 0, maximum
        /// 1024. Does not apply to a system administrator without a tenant.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 1024.</exception>
        public int MaxConcurrentPerTenant
        {
            get
            {
                return _MaxConcurrentPerTenant;
            }
            set
            {
                if (value < 0 || value > 1024) throw new ArgumentOutOfRangeException(nameof(MaxConcurrentPerTenant), "MaxConcurrentPerTenant must be between 0 and 1024.");
                _MaxConcurrentPerTenant = value;
            }
        }

        /// <summary>
        /// Longest time one script may run, in milliseconds. 0 uses the node's own limit, and a value above the node's
        /// limit has no effect. Default 5000, minimum 0, maximum 600000. Does not apply to a system administrator
        /// without a tenant.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 600000.</exception>
        public int MaxDurationMs
        {
            get
            {
                return _MaxDurationMs;
            }
            set
            {
                if (value < 0 || value > 600000) throw new ArgumentOutOfRangeException(nameof(MaxDurationMs), "MaxDurationMs must be between 0 and 600000.");
                _MaxDurationMs = value;
            }
        }

        /// <summary>
        /// Whether the audit record of <c>FUNCTION LOAD</c> also stores the library's source, up to 65536 characters.
        /// Default false: the record names the library and its size only, because source can hold secrets.
        /// </summary>
        public bool AuditFunctionSource { get; set; } = false;

        /// <summary>
        /// Whether scripts may write to the node's log with <c>redis.log</c>. Default false: the calls do nothing.
        /// </summary>
        public bool AllowLog { get; set; } = false;

        private int _MaxConcurrentPerTenant = 4;
        private int _MaxDurationMs = 5000;
    }
}
