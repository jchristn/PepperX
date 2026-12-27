namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Threading;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Enums;

    /// <summary>
    /// What every engine operation receives besides its request: the container, who is calling, the reply shape
    /// they want, and the command's notion of now. Keys are in the request (their roles differ per command); the
    /// cancellation token is a separate parameter on every method (§9).
    /// <para>
    /// A context is cheap and may be reused for many commands on one connection; set <see cref="NowUtc"/> only
    /// for one command or one transaction.
    /// </para>
    /// </summary>
    public sealed class DataTypeContext
    {
        #region Public-Members

        /// <summary>
        /// The container the keys live in.
        /// </summary>
        public DataTypeContainer Container { get; }

        /// <summary>
        /// Calling protocol, for events, telemetry, and request history.
        /// </summary>
        public CommandSourceEnum Source { get; set; } = CommandSourceEnum.Resp;

        /// <summary>
        /// Reply shape for <see cref="DataTypeCommand.ExecuteAsync"/> and the family reply mappers. The JSON
        /// command endpoints use <see cref="ReplyProtocolEnum.Resp3"/>.
        /// </summary>
        public ReplyProtocolEnum ReplyProtocol { get; set; } = ReplyProtocolEnum.Resp2;

        /// <summary>
        /// The command's notion of now (UTC), or null for the engine's clock (Memory: the node's UTC clock;
        /// Durable: PostgreSQL's <c>now()</c>). When set, both engines must use it for every expiry decision and
        /// time-based reply (TTL, stream ids for <c>*</c>, idle times), so tests and transactions are
        /// deterministic. The transaction hook sets one value for every command of a transaction, as Redis freezes
        /// its command time during <c>EXEC</c>.
        /// </summary>
        public DateTime? NowUtc
        {
            get
            {
                return _NowUtc;
            }
            set
            {
                if (value.HasValue && value.Value.Kind != DateTimeKind.Utc) throw new ArgumentException("NowUtc must be a UTC time.", nameof(NowUtc));
                _NowUtc = value;
            }
        }

        /// <summary>
        /// Do not update the access clock or LFU counter of keys read (Redis <c>CLIENT NO-TOUCH</c>; also set for
        /// reads by the dashboard and other introspection).
        /// </summary>
        public bool NoTouch { get; set; } = false;

        /// <summary>
        /// False in a deny-blocking context (a command inside <c>EXEC</c>). Commands whose blocking form Redis refuses
        /// there (<c>TS.READ ... BLOCK</c>) reply that error when this is false; list, sorted-set, and stream blocking
        /// commands simply run their non-blocking try. Default true: a caller that cannot park a command (the engine
        /// directly, REST, WebSockets, MCP) still gets the non-blocking try.
        /// </summary>
        public bool CanBlock { get; set; } = true;

        /// <summary>
        /// The block timed out: a command with a timeout reply of its own (<c>TS.READ</c>) replies with what is
        /// available instead of reporting that it would block.
        /// </summary>
        public bool BlockTimedOut { get; set; } = false;

        /// <summary>
        /// Resolves RESP database indexes for <c>COPY ... DB</c> and <c>MOVE</c>, or null when the caller has no
        /// database mapping. With no resolver, <c>COPY ... DB</c> and <c>MOVE</c> fail with
        /// <see cref="RedisErrors.DatabaseIndexOutOfRange"/>, as for an unmapped index.
        /// </summary>
        public IDataTypeContainerResolver? ContainerResolver { get; set; } = null;

        /// <summary>
        /// The caller neither keeps nor changes the byte arrays it passes in or gets back (the RESP handler, which
        /// parses fresh arguments for each command and serializes each reply at once), so the Memory engine may
        /// store and return them without copying. Default false: every other caller (REST, WebSockets, MCP, and
        /// code calling the engine in process) gets its own copies both ways, as with envelopes.
        /// </summary>
        public bool SharesBuffers { get; set; } = false;

        #endregion

        #region Internal-Members

        /// <summary>
        /// What the caller may do with scripts, or null when it may not run any.
        /// </summary>
        internal PepperX.Core.Scripting.Host.ScriptAccess? Scripts { get; set; } = null;

        /// <summary>
        /// Canceled when the caller is gone or the node stops. A script ends then, unless it has writes that cannot be undone.
        /// </summary>
        internal CancellationToken Closing { get; set; } = CancellationToken.None;

        /// <summary>
        /// Counts the replies of scripts until the caller has sent them, or null.
        /// </summary>
        internal ScriptReplyMemory? ScriptReplies { get; set; } = null;

        /// <summary>
        /// The transaction or script this command is part of, which sees to what clients cache after it has committed (FP13); null for a
        /// command of its own.
        /// </summary>
        internal CommandCaching? Caching { get; set; } = null;

        /// <summary>
        /// The client whose own opens of a file, over NFS or SMB, do not refuse the command: empty when it names none. Null, the
        /// default, when the command does not check share modes (archive/FILE_PROTOCOLS_PLAN.md FP6.8), as for work that no client of an object protocol
        /// asked for.
        /// </summary>
        public string? ShareClient { get; set; } = null;

        #endregion

        #region Private-Members

        private DateTime? _NowUtc = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container.</param>
        public DataTypeContext(DataTypeContainer container)
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A copy of this context with every setting, for a transaction entry or a second container.
        /// </summary>
        /// <param name="container">Container for the copy, or null to keep this one.</param>
        /// <returns>Copy.</returns>
        public DataTypeContext Clone(DataTypeContainer? container = null)
        {
            DataTypeContext copy = new DataTypeContext(container ?? Container);
            copy.Source = Source;
            copy.ShareClient = ShareClient;
            copy.Caching = Caching;
            copy.ReplyProtocol = ReplyProtocol;
            copy._NowUtc = _NowUtc;
            copy.NoTouch = NoTouch;
            copy.CanBlock = CanBlock;
            copy.BlockTimedOut = BlockTimedOut;
            copy.ContainerResolver = ContainerResolver;
            copy.SharesBuffers = SharesBuffers;
            copy.Scripts = Scripts;
            copy.Closing = Closing;
            copy.ScriptReplies = ScriptReplies;
            return copy;
        }

        /// <summary>
        /// <see cref="NowUtc"/> as Unix milliseconds, or the fallback when it is not set.
        /// </summary>
        /// <param name="fallbackUnixMs">The engine's own clock.</param>
        /// <returns>Unix milliseconds.</returns>
        public long NowUnixMs(long fallbackUnixMs)
        {
            if (!_NowUtc.HasValue) return fallbackUnixMs;
            return new DateTimeOffset(_NowUtc.Value).ToUnixTimeMilliseconds();
        }

        #endregion
    }
}
