namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Services;

    /// <summary>
    /// Per-connection RESP state: the client id, the selected database index (which maps to a container) or the
    /// container selected by name (<c>PEPPERX.SELECT</c>), the
    /// negotiated protocol version, the client name and library, the <c>CLIENT NO-EVICT</c> and
    /// <c>CLIENT NO-TOUCH</c> switches, and the bookkeeping <c>CLIENT INFO</c> and <c>CLIENT LIST</c> report.
    /// </summary>
    public sealed class RespConnectionState
    {
        #region Public-Members

        /// <summary>
        /// Connection id (<c>CLIENT ID</c>), unique and increasing per node.
        /// </summary>
        public long Id { get; set; } = 0;

        /// <summary>
        /// Selected database index. Default 0.
        /// </summary>
        public int DatabaseIndex { get; set; } = 0;

        /// <summary>
        /// The container selected by name with <c>PEPPERX.SELECT</c>, or null while the connection addresses the
        /// database index <see cref="DatabaseIndex"/> (the default, and after <c>SELECT</c> or <c>RESET</c>). When
        /// set, it takes precedence over <see cref="DatabaseIndex"/>.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// The snapshot this connection reads (<c>PEPPERX.SNAPSHOT.SELECT</c>), or null for live data.
        /// </summary>
        internal RespSnapshotSession? Snapshot { get; private set; } = null;

        /// <summary>
        /// Read a snapshot from now on, leaving any other.
        /// </summary>
        /// <param name="session">Session.</param>
        internal void EnterSnapshot(RespSnapshotSession session)
        {
            LeaveSnapshot();
            Snapshot = session;
        }

        /// <summary>
        /// Return to live data.
        /// </summary>
        internal void LeaveSnapshot()
        {
            RespSnapshotSession? session = Snapshot;
            Snapshot = null;
            session?.Dispose();
        }

        /// <summary>
        /// Whether the connection negotiated RESP3 (via HELLO 3). Default false (RESP2).
        /// </summary>
        public bool Resp3 { get; set; } = false;

        /// <summary>
        /// Client name set via CLIENT SETNAME or HELLO SETNAME. Default empty.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Client library name (<c>CLIENT SETINFO LIB-NAME</c>).
        /// </summary>
        public string LibraryName { get; set; } = string.Empty;

        /// <summary>
        /// Client library version (<c>CLIENT SETINFO LIB-VER</c>).
        /// </summary>
        public string LibraryVersion { get; set; } = string.Empty;

        /// <summary>
        /// <c>CLIENT NO-EVICT</c>.
        /// </summary>
        public bool NoEvict { get; set; } = false;

        /// <summary>
        /// <c>CLIENT NO-TOUCH</c>: commands do not update access times.
        /// </summary>
        public bool NoTouch { get; set; } = false;

        /// <summary>
        /// Remote address (<c>ip:port</c>).
        /// </summary>
        public string RemoteAddress { get; set; } = string.Empty;

        /// <summary>
        /// Local address (<c>ip:port</c>).
        /// </summary>
        public string LocalAddress { get; set; } = string.Empty;

        /// <summary>
        /// When the connection was accepted.
        /// </summary>
        public DateTime ConnectedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the connection last ran a command.
        /// </summary>
        public DateTime LastCommandUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The last command's name, lower case (<c>client|info</c>).
        /// </summary>
        public string LastCommand { get; set; } = "NULL";

        /// <summary>
        /// Commands this connection has run.
        /// </summary>
        public long CommandCount { get; set; } = 0;

        /// <summary>
        /// Bytes read from this connection.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Bytes written to this connection.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// The container resolved for <see cref="DatabaseIndex"/>, cached to avoid a database lookup on every
        /// command. Null until first resolved.
        /// </summary>
        public DataTypeContainer? ResolvedContainer { get; set; } = null;

        /// <summary>
        /// The database index <see cref="ResolvedContainer"/> was resolved for. -1 until first resolved; a
        /// mismatch with <see cref="DatabaseIndex"/> (after a SELECT) forces re-resolution.
        /// </summary>
        public int ResolvedForIndex { get; set; } = -1;

        /// <summary>
        /// The <see cref="ContainerName"/> (the same string instance) <see cref="ResolvedContainer"/> was resolved
        /// for, or null when it was resolved for a database index. A mismatch (after a <c>PEPPERX.SELECT</c> or a
        /// <c>SELECT</c>) forces re-resolution.
        /// </summary>
        public string? ResolvedForName { get; set; } = null;

        /// <summary>
        /// The handler's container generation when <see cref="ResolvedContainer"/> was resolved. A container deleted since, on
        /// any node, changes the generation and forces re-resolution.
        /// </summary>
        internal long ResolvedGeneration { get; set; } = 0;

        /// <summary>
        /// The handler's container generation at the first <c>WATCH</c> of the transaction.
        /// </summary>
        internal long WatchGeneration { get; set; } = 0;

        /// <summary>Protocol error text of the malformed request that ends this connection, set by the listener.</summary>
        public string? ProtocolError { get; set; } = null;

        /// <summary>
        /// Whether the client asked to close the connection (<c>QUIT</c>).
        /// </summary>
        public bool CloseRequested { get; set; } = false;

        /// <summary>
        /// Transaction state (<c>MULTI</c> and <c>WATCH</c>).
        /// </summary>
        public TransactionState Transaction { get; } = new TransactionState();

        /// <summary>
        /// Commands queued inside <c>MULTI</c>, as received.
        /// </summary>
        public List<IReadOnlyList<byte[]>> Queued { get; } = new List<IReadOnlyList<byte[]>>();

        /// <summary>
        /// Whether a blocking command is waiting.
        /// </summary>
        public bool Blocked { get; set; } = false;

        /// <summary>
        /// Whether the connection closed while a blocking command waited. The commands behind it do not run, as in Redis.
        /// </summary>
        internal bool LeftWhileBlocked { get; set; } = false;

        /// <summary>
        /// Cancelled when the connection closes (ends a blocked wait).
        /// </summary>
        public CancellationTokenSource Closing { get; } = new CancellationTokenSource();

        /// <summary>
        /// Replies of scripts that are not in the output buffer yet, or null when the connection has run none.
        /// </summary>
        internal ScriptReplyMemory? ScriptReplies { get; set; } = null;

        /// <summary>
        /// What the connection's scripts may do (<c>PEPPERX.SCRIPTCONTEXT</c>), or null for no rules.
        /// </summary>
        internal ScriptAccess? ScriptAccess { get; set; } = null;

        /// <summary>
        /// The listener's identifier for the connection.
        /// </summary>
        public Guid ClientGuid { get; set; } = Guid.Empty;

        /// <summary>
        /// Frames emitted by subscribe commands running inside <c>EXEC</c>; null outside <c>EXEC</c>.
        /// </summary>
        internal List<CommandReply>? ExecFrames { get; set; } = null;

        /// <summary>
        /// Raw reply bytes to write in place of a reply (an <c>EXEC</c> that ran subscribe commands).
        /// </summary>
        internal byte[]? RawReply { get; set; } = null;

        /// <summary>
        /// The connection's output.
        /// </summary>
        internal RespOutbound? Outbound { get; set; } = null;

        /// <summary>
        /// The connection's pub/sub side, created on first subscribe.
        /// </summary>
        internal RespSubscriber? Subscriber { get; set; } = null;

        /// <summary>
        /// Analytics of the connection (M25.3); null while analytics is not attached.
        /// </summary>
        internal RespAnalyticsState? Analytics { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate default connection state.
        /// </summary>
        public RespConnectionState()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Restore the state <c>RESET</c> clears: protocol, database (and a container selected by name), name,
        /// library, switches.
        /// </summary>
        public void Reset()
        {
            LeaveSnapshot();
            DatabaseIndex = 0;
            ContainerName = null;
            ResolvedForName = null;
            Resp3 = false;
            Name = string.Empty;
            NoEvict = false;
            NoTouch = false;
            ResolvedContainer = null;
            ResolvedForIndex = -1;
            ScriptAccess = null;
        }

        #endregion
    }
}
