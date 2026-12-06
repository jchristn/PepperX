namespace PepperX.Server.Api.Resp
{
    using System;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Per-connection RESP state: the client id, the selected database index (which maps to a container), the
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
        /// Whether the client asked to close the connection (<c>QUIT</c>).
        /// </summary>
        public bool CloseRequested { get; set; } = false;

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
        /// Restore the state <c>RESET</c> clears: protocol, database, name, library, switches.
        /// </summary>
        public void Reset()
        {
            DatabaseIndex = 0;
            Resp3 = false;
            Name = string.Empty;
            NoEvict = false;
            NoTouch = false;
            ResolvedContainer = null;
            ResolvedForIndex = -1;
        }

        #endregion
    }
}
