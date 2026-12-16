namespace PepperX.Core.Settings
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// Redis RESP listener configuration.
    /// </summary>
    public class RespSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the RESP listener is enabled. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Listen port. Clamped to the range 1 to 65535. Default 6379.
        /// </summary>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// Number of RESP database indices, each mapping to a container. Clamped to the range 1 to 256.
        /// Default 16.
        /// </summary>
        public int DatabaseCount
        {
            get
            {
                return _DatabaseCount;
            }
            set
            {
                _DatabaseCount = Math.Clamp(value, 1, 256);
            }
        }

        /// <summary>
        /// Container name prefix for RESP databases (e.g. "resp" yields "resp0".."respN"). Must be a valid
        /// container name prefix. Default "resp".
        /// </summary>
        public string ContainerPrefix
        {
            get
            {
                return _ContainerPrefix;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(ContainerPrefix));
                _ContainerPrefix = value;
            }
        }

        /// <summary>
        /// Maximum inline value size in bytes accepted over RESP. Clamped to the range 1 KiB to 512 MiB.
        /// Default 64 MiB.
        /// </summary>
        public long MaxValueBytes
        {
            get
            {
                return _MaxValueBytes;
            }
            set
            {
                _MaxValueBytes = Math.Clamp(value, 1024L, 536870912L);
            }
        }

        /// <summary>
        /// Obsolete since v0.2.0 and ignored: read-modify-write commands are atomic under a key lock in both
        /// modes. Still accepted in settings files so older files load. Clamped to the range 1 to 100.
        /// Default 8.
        /// </summary>
        public int CasRetryCount
        {
            get
            {
                return _CasRetryCount;
            }
            set
            {
                _CasRetryCount = Math.Clamp(value, 1, 100);
            }
        }

        /// <summary>
        /// Keyspace notification classes in Redis <c>notify-keyspace-events</c> syntax. Empty (the default)
        /// turns notifications off. Valid strings are stored in Redis's canonical form; an invalid string is
        /// kept as given and reported by <see cref="Validate"/>.
        /// </summary>
        public string NotifyKeyspaceEvents
        {
            get
            {
                return _NotifyKeyspaceEvents;
            }
            set
            {
                KeyspaceEventClassEnum flags;
                if (KeyspaceEventFlags.TryParse(value, out flags)) _NotifyKeyspaceEvents = KeyspaceEventFlags.Format(flags);
                else _NotifyKeyspaceEvents = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Most commands queued in one MULTI transaction. Clamped to the range 1 to 1,000,000. Default 10,000.
        /// </summary>
        public int MaxTransactionCommands
        {
            get
            {
                return _MaxTransactionCommands;
            }
            set
            {
                _MaxTransactionCommands = Math.Clamp(value, 1, 1000000);
            }
        }

        /// <summary>
        /// Most pub/sub channel and pattern subscriptions per connection. Clamped to the range 1 to
        /// 1,000,000. Default 10,000.
        /// </summary>
        public int MaxSubscriptionsPerConnection
        {
            get
            {
                return _MaxSubscriptionsPerConnection;
            }
            set
            {
                _MaxSubscriptionsPerConnection = Math.Clamp(value, 1, 1000000);
            }
        }

        /// <summary>
        /// Bytes of undelivered pub/sub messages a subscriber may hold before it is disconnected, like
        /// Redis's pubsub output buffer limit. Clamped to the range 1 MiB to 1 GiB. Default 32 MiB.
        /// </summary>
        public long PubSubOutputBufferBytes
        {
            get
            {
                return _PubSubOutputBufferBytes;
            }
            set
            {
                _PubSubOutputBufferBytes = Math.Clamp(value, 1048576L, 1073741824L);
            }
        }

        /// <summary>
        /// Redis <c>stream-node-max-entries</c>: the most entries in one stream node (0 for no entry limit, nodes
        /// then close at 4096 bytes only). Both engines read it live to lay out stream nodes for approximate trims
        /// (<c>XADD</c>/<c>XTRIM</c> with <c>~</c>, whose default <c>LIMIT</c> is 100 times this value),
        /// <c>XINFO STREAM</c>'s <c>radix-tree-keys</c>, and <c>DUMP</c> payloads. Clamped to the range 0 to
        /// 1,000,000. Default 100.
        /// </summary>
        public int StreamNodeMaxEntries
        {
            get
            {
                return _StreamNodeMaxEntries;
            }
            set
            {
                _StreamNodeMaxEntries = Math.Clamp(value, 0, 1000000);
            }
        }

        /// <summary>
        /// Redis <c>stream-node-max-bytes</c>: a stream node closes when its listpack would reach this many bytes
        /// (0 for no byte limit, then only the 1 GiB listpack limit and <see cref="StreamNodeMaxEntries"/> apply).
        /// Both engines read it live with <see cref="StreamNodeMaxEntries"/> to lay out stream nodes for approximate
        /// trims, <c>XINFO STREAM</c>'s <c>radix-tree-keys</c>, and <c>DUMP</c> payloads. Zero or greater. Default 4096.
        /// </summary>
        public long StreamNodeMaxBytes
        {
            get
            {
                return _StreamNodeMaxBytes;
            }
            set
            {
                _StreamNodeMaxBytes = value < 0 ? 0 : value;
            }
        }

        /// <summary>
        /// PROXY protocol v2 on the RESP listener, for clients behind a TCP load balancer. Off by default.
        /// </summary>
        public ProxyProtocolSettings ProxyProtocol
        {
            get
            {
                return _ProxyProtocol;
            }
            set
            {
                _ProxyProtocol = value ?? new ProxyProtocolSettings();
            }
        }

        /// <summary>
        /// Lua scripts. On by default.
        /// </summary>
        public ScriptingSettings Scripting
        {
            get
            {
                return _Scripting;
            }
            set
            {
                _Scripting = value ?? new ScriptingSettings();
            }
        }

        #endregion

        #region Private-Members

        private int _Port = 6379;
        private int _DatabaseCount = 16;
        private string _ContainerPrefix = "resp";
        private long _MaxValueBytes = 67108864L;
        private int _CasRetryCount = 8;
        private string _NotifyKeyspaceEvents = String.Empty;
        private int _MaxTransactionCommands = 10000;
        private int _MaxSubscriptionsPerConnection = 10000;
        private long _PubSubOutputBufferBytes = 33554432L;
        private int _StreamNodeMaxEntries = 100;
        private long _StreamNodeMaxBytes = 4096;
        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();
        private ScriptingSettings _Scripting = new ScriptingSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate RESP settings.
        /// </summary>
        public RespSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The parsed keyspace notification classes; none when the flag string is invalid.
        /// </summary>
        /// <returns>Classes.</returns>
        public KeyspaceEventClassEnum GetKeyspaceEventClasses()
        {
            KeyspaceEventClassEnum flags;
            return KeyspaceEventFlags.TryParse(_NotifyKeyspaceEvents, out flags) ? flags : KeyspaceEventClassEnum.None;
        }

        /// <summary>
        /// Report invalid values, naming the field.
        /// </summary>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            KeyspaceEventClassEnum flags;
            if (!KeyspaceEventFlags.TryParse(_NotifyKeyspaceEvents, out flags))
            {
                error = "Resp.NotifyKeyspaceEvents: " + KeyspaceEventFlags.InvalidCharacterMessage;
                return false;
            }

            if (!_ProxyProtocol.Validate("Resp.ProxyProtocol", out error)) return false;
            if (!_Scripting.Validate("Resp.Scripting", out error)) return false;

            error = null;
            return true;
        }

        #endregion
    }
}
