namespace PepperX.Core.DataTypes.Engine
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// A parsed data-type command: its request, the engine operation it calls, and the reply mapper that turns
    /// the typed result into the exact Redis reply. Produced by
    /// <see cref="DataTypeCommandParser"/> so RESP, the REST command and transaction endpoints, WebSockets, MCP,
    /// <c>MULTI</c>/<c>EXEC</c>, and the blocking registry all parse, execute, and reply identically.
    /// <para>
    /// Errors: <see cref="ExecuteAsync"/> throws <see cref="PepperX.Core.Exceptions.CommandException"/> with the
    /// Redis text (and <see cref="PepperX.Core.Exceptions.InsufficientStorageException"/> for Memory-mode OOM).
    /// Callers turn them into an error reply (RESP), a <c>400 CommandError</c> (REST), or an error entry in a
    /// transaction's replies.
    /// </para>
    /// </summary>
    public abstract class DataTypeCommand
    {
        #region Public-Members

        /// <summary>
        /// The command's table entry (for a subcommand, the subcommand's entry).
        /// </summary>
        public DataTypeCommandSpec Spec { get; }

        /// <summary>
        /// Upper-case name as Redis reports it in errors and statistics (<c>HSET</c>, <c>XGROUP|CREATE</c>).
        /// </summary>
        public string Name => Spec.Name;

        /// <summary>
        /// The request.
        /// </summary>
        public DataTypeRequest Request { get; }

        /// <summary>
        /// Keys the command touches in its container (see <see cref="DataTypeRequest.GetKeys"/>).
        /// </summary>
        public IReadOnlyList<string> Keys => Request.GetKeys();

        /// <summary>
        /// For the blocking forms (<c>BLPOP</c>, <c>BZMPOP</c>, <c>XREAD BLOCK</c>, ...): the timeout in seconds as
        /// parsed (0 means forever). Null for a non-blocking command. Executed directly (for example inside
        /// <c>MULTI</c>), a blocking command behaves as its non-blocking try and replies with the timeout reply when
        /// nothing is available, as Redis does.
        /// </summary>
        public double? BlockTimeoutSeconds { get; set; } = null;

        /// <summary>
        /// Whether the command needs its whole container (<c>FLUSHDB</c>, a script), and not only its keys.
        /// </summary>
        public virtual bool IsContainerWide => Spec.IsContainerWide;

        /// <summary>
        /// Whether the command can write.
        /// </summary>
        public virtual bool MayWrite => Spec.IsWrite;

        /// <summary>
        /// Whether the command can touch a database that its arguments do not name (a script that calls <c>SELECT</c>).
        /// </summary>
        public virtual bool ReachesOtherDatabases => false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="spec">Table entry.</param>
        /// <param name="request">Request.</param>
        protected DataTypeCommand(DataTypeCommandSpec spec, DataTypeRequest request)
        {
            Spec = spec ?? throw new System.ArgumentNullException(nameof(spec));
            Request = request ?? throw new System.ArgumentNullException(nameof(request));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the command against an engine and map its result to the reply for
        /// <see cref="DataTypeContext.ReplyProtocol"/>.
        /// </summary>
        /// <param name="engine">Engine (inside a transaction, the transaction-scoped engine).</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public abstract Task<CommandReply> ExecuteAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token = default);

        /// <summary>
        /// For a blocking command: whether a reply from <see cref="ExecuteAsync"/> means nothing was served yet, so
        /// the blocking registry keeps waiting. The non-blocking try of every blocking command replies null exactly
        /// when nothing was served.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>True when the client should keep waiting.</returns>
        public bool IsBlockingMiss(CommandReply reply)
        {
            return BlockTimeoutSeconds.HasValue && reply != null && reply.IsNull;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name;
        }

        #endregion
    }
}
