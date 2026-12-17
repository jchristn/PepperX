namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A script to run with <see cref="IScriptEngine.ScriptExecuteAsync"/>. Not thread-safe; do not change it while the
    /// script runs.
    /// </summary>
    public sealed class ScriptExecutionRequest
    {
        #region Public-Members

        /// <summary>
        /// Runs the script's commands.
        /// </summary>
        public ScriptBody Body { get; }

        /// <summary>
        /// The keys that the script declared. Durable mode locks them before the body starts; a key that it touches without
        /// declaring it is locked when a command first names it. Default empty.
        /// </summary>
        public IReadOnlyList<DataTypeLockKey> Keys
        {
            get
            {
                return _Keys;
            }
            set
            {
                _Keys = value ?? Array.Empty<DataTypeLockKey>();
            }
        }

        /// <summary>
        /// The script's identifier (its SHA1), for reports of what is running. Default empty; null is stored as empty.
        /// </summary>
        public string ScriptId
        {
            get
            {
                return _ScriptId;
            }
            set
            {
                _ScriptId = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Whether the script may touch a database other than its own (<c>SELECT</c>, <c>MOVE</c>, <c>COPY ... DB</c>,
        /// <c>FLUSHALL</c>). Default false. In Memory mode such a script holds every container while it runs.
        /// </summary>
        public bool ReachesOtherDatabases { get; set; } = false;

        /// <summary>
        /// The only containers that a script with <see cref="ReachesOtherDatabases"/> may touch, or null for every container.
        /// Default null. In Memory mode the script then holds these and leaves the others free.
        /// </summary>
        public IReadOnlyList<DataTypeContainer>? Containers { get; set; } = null;

        /// <summary>
        /// Whether the script is known to touch no key but <see cref="Keys"/>, and to be short. Memory mode then holds the locks
        /// of those keys instead of the container, and a command on anything else is an internal error. Durable mode locks keys
        /// one by one in any case.
        /// </summary>
        public bool TouchesOnlyKeys { get; set; } = false;

        /// <summary>
        /// Whether a script that touches only its keys may read whole values or ranges. Then it runs alone after all when its keys
        /// hold much.
        /// </summary>
        public bool ReadsWholeValues { get; set; } = false;

        /// <summary>
        /// Whether such a script may read single elements of its keys.
        /// </summary>
        public bool ReadsElements { get; set; } = false;

        /// <summary>
        /// How many writes such a script can make at most.
        /// </summary>
        public int Writes { get; set; } = 0;

        /// <summary>
        /// How long the texts can be that such a script writes, apart from what its keys hold, in bytes.
        /// </summary>
        public long TextBytes { get; set; } = 0;

        /// <summary>
        /// Set by the engine when a script that touches only its keys ran alone after all: why.
        /// </summary>
        public string? ExclusiveReason { get; set; } = null;

        /// <summary>
        /// Whether the script may not write (<c>EVAL_RO</c>, the <c>no-writes</c> flag). Default false. Its write commands
        /// get an error reply.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Whether the script may write while memory is over the limit (the <c>allow-oom</c> flag). Default false: its first
        /// command that can add memory is then refused, as in Redis. Memory mode only.
        /// </summary>
        public bool AllowOom { get; set; } = false;

        /// <summary>
        /// Whether this is a function of a library. Callers that wait for it are then told to use <c>FUNCTION KILL</c>.
        /// </summary>
        public bool IsFunction { get; set; } = false;

        /// <summary>
        /// Whether memory over the limit can make the script fail. Then it waits for memory before it starts, where that can help. Default: true.
        /// </summary>
        public bool NeedsMemory { get; set; } = true;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Whether the script waits for memory: it needs some, and writes.
        /// </summary>
        internal bool WaitsForMemory => NeedsMemory && !ReadOnly && !AllowOom;

        /// <summary>
        /// The caller's place among the scripts that run, given up while the script waits for memory, or null.
        /// </summary>
        internal ScriptSlot? Slot { get; set; } = null;

        /// <summary>
        /// Called in Durable mode once the script has its slot, before it waits for a connection or a lock: its time starts to run.
        /// </summary>
        internal Action? Starting { get; set; } = null;

        /// <summary>
        /// Called in Durable mode just before the commit, or null. Answers false when the script was killed, so it must be undone.
        /// After true nothing can stop it.
        /// </summary>
        internal Func<bool>? Committing { get; set; } = null;

        /// <summary>
        /// Called when the commit after <see cref="Committing"/> failed and the script is undone, or null.
        /// </summary>
        internal Action? CommitFailed { get; set; } = null;

        #endregion

        #region Private-Members

        private string _ScriptId = String.Empty;
        private IReadOnlyList<DataTypeLockKey> _Keys = Array.Empty<DataTypeLockKey>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="body">Runs the script's commands.</param>
        /// <exception cref="ArgumentNullException">The body is null.</exception>
        public ScriptExecutionRequest(ScriptBody body)
        {
            Body = body ?? throw new ArgumentNullException(nameof(body));
        }

        #endregion
    }
}
