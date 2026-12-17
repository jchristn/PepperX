namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Limits of one run. A script cannot catch the error that stops it at one of the first three.
    /// </summary>
    internal sealed class ScriptLimits
    {
        #region Internal-Members

        /// <summary>
        /// The limit on time that an error names. It is longer than <see cref="MaxDuration"/> when scripts before this one, in the same
        /// transaction, have used a part of it.
        /// </summary>
        internal TimeSpan NominalDuration
        {
            get
            {
                return _NominalDuration ?? _MaxDuration;
            }
            set
            {
                _NominalDuration = value;
            }
        }

        /// <summary>
        /// Longest time a script may run. Default: 30 seconds. Minimum: 1 millisecond.
        /// </summary>
        internal TimeSpan MaxDuration
        {
            get
            {
                return _MaxDuration;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromMilliseconds(1), nameof(MaxDuration));
                _MaxDuration = value;
            }
        }

        /// <summary>
        /// Most memory a script's values may use, in bytes. Default: 64 MiB. Minimum: 1 MiB.
        /// </summary>
        internal long MaxMemoryBytes
        {
            get
            {
                return _MaxMemoryBytes;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1024L * 1024, nameof(MaxMemoryBytes));
                _MaxMemoryBytes = value;
            }
        }

        /// <summary>
        /// Most commands a script may call. Default: 100,000. Minimum: 1.
        /// </summary>
        internal int MaxCommands
        {
            get
            {
                return _MaxCommands;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxCommands));
                _MaxCommands = value;
            }
        }

        /// <summary>
        /// Deepest nesting of tables in a reply. Deeper tables become an error inside the reply, as in Redis.
        /// Default: 128. Minimum: 1. Maximum: 512, because the reply is built and written recursively.
        /// </summary>
        internal int MaxReplyDepth
        {
            get
            {
                return _MaxReplyDepth;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxReplyDepth));
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 512, nameof(MaxReplyDepth));
                _MaxReplyDepth = value;
            }
        }

        /// <summary>
        /// Memory that all scripts of the node share, or null for none. The caller has reserved the first part for this run.
        /// </summary>
        internal LuaMemoryPool? Pool { get; set; } = null;

        /// <summary>
        /// Whether the script may write to the server's log. Default: true.
        /// </summary>
        internal bool AllowLog { get; set; } = true;

        #endregion

        #region Private-Members

        private TimeSpan? _NominalDuration = null;
        private TimeSpan _MaxDuration = TimeSpan.FromSeconds(30);
        private long _MaxMemoryBytes = 64L * 1024 * 1024;
        private int _MaxCommands = 100_000;
        private int _MaxReplyDepth = 128;

        #endregion
    }
}
