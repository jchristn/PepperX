namespace PepperX.Core.Scripting
{
    using System;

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
        /// Whether the script may not write (<c>EVAL_RO</c>, the <c>no-writes</c> flag). Default false. Its write commands
        /// get an error reply.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Whether the script may write while memory is over the limit (the <c>allow-oom</c> flag). Default false: its first
        /// command that can add memory is then refused, as in Redis. Memory mode only.
        /// </summary>
        public bool AllowOom { get; set; } = false;

        #endregion

        #region Private-Members

        private string _ScriptId = String.Empty;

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
