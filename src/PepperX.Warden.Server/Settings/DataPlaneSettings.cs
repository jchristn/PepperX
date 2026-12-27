namespace PepperX.Warden.Server.Settings
{
    using System;
    using PepperX.Warden.Core.S3;

    /// <summary>
    /// The client-facing listeners, one per PepperX surface. Ports default to PepperX's own so existing clients
    /// only add credentials.
    /// </summary>
    public class DataPlaneSettings
    {
        /// <summary>
        /// REST API listener. Default port 8000. Never null.
        /// </summary>
        public ListenerSettings Rest
        {
            get { return _Rest; }
            set { _Rest = value ?? new ListenerSettings(8000); }
        }

        /// <summary>
        /// S3 listener. Default port 8001. Never null.
        /// </summary>
        public ListenerSettings S3
        {
            get { return _S3; }
            set { _S3 = value ?? new ListenerSettings(8001); }
        }

        /// <summary>
        /// WebSockets listener. Default port 8002. Never null.
        /// </summary>
        public ListenerSettings Websockets
        {
            get { return _Websockets; }
            set { _Websockets = value ?? new ListenerSettings(8002); }
        }

        /// <summary>
        /// MCP over HTTP listener. Default port 8003. Never null.
        /// </summary>
        public ListenerSettings McpHttp
        {
            get { return _McpHttp; }
            set { _McpHttp = value ?? new ListenerSettings(8003); }
        }

        /// <summary>
        /// MCP over TCP listener. Default port 8004. Never null.
        /// </summary>
        public ListenerSettings McpTcp
        {
            get { return _McpTcp; }
            set { _McpTcp = value ?? new ListenerSettings(8004); }
        }

        /// <summary>
        /// RESP listener. Default port 6379. Never null.
        /// </summary>
        public ListenerSettings Resp
        {
            get { return _Resp; }
            set { _Resp = value ?? new ListenerSettings(6379); }
        }

        /// <summary>
        /// NFS listener (archive/FILE_PROTOCOLS_PLAN.md FP9.1). Off by default. Never null.
        /// </summary>
        public NfsListenerSettings Nfs
        {
            get { return _Nfs; }
            set { _Nfs = value ?? new NfsListenerSettings(); }
        }

        /// <summary>
        /// SMB listener (archive/FILE_PROTOCOLS_PLAN.md FP10.1). Off by default. Never null.
        /// </summary>
        public SmbListenerSettings Smb
        {
            get { return _Smb; }
            set { _Smb = value ?? new SmbListenerSettings(); }
        }

        /// <summary>
        /// S3 protocol options (W9): accepted SigV4 regions and service, clock skew, presigned URL lifetime, and the
        /// response buffer limits for bucket name rewriting. Never null.
        /// </summary>
        public S3Options S3Protocol
        {
            get { return _S3Protocol; }
            set { _S3Protocol = value ?? new S3Options(); }
        }

        /// <summary>
        /// REST protocol limits (W8): the decision body limit, the response buffer limits for container name
        /// rewriting, and the largest list page. Never null.
        /// </summary>
        public RestProtocolSettings RestProtocol
        {
            get { return _RestProtocol; }
            set { _RestProtocol = value ?? new RestProtocolSettings(); }
        }

        /// <summary>
        /// MCP over HTTP protocol limits (W10): the decision body limit, the reply buffer limit, the session binding
        /// lifetime, and the learned affinity lifetime. Never null.
        /// </summary>
        public McpProtocolSettings McpProtocol
        {
            get { return _McpProtocol; }
            set { _McpProtocol = value ?? new McpProtocolSettings(); }
        }

        /// <summary>
        /// WebSocket protocol limits and policy (W11): the largest message, closing after repeated denials, the
        /// <c>access_token</c> query parameter, and the credential recheck interval. Never null.
        /// </summary>
        public WebsocketProtocolSettings WebsocketProtocol
        {
            get { return _WebsocketProtocol; }
            set { _WebsocketProtocol = value ?? new WebsocketProtocolSettings(); }
        }

        /// <summary>
        /// Largest body, reply, or message any data plane inspects: 128 MiB, PepperX's largest message. Switchboard 7.2
        /// itself allows 256 MiB.
        /// </summary>
        public const int MaxInspectedBytes = 128 * 1024 * 1024;

        /// <summary>
        /// Most bytes the embedded Switchboard holds at once, across every surface, for bodies, replies, single events,
        /// and WebSocket messages being inspected (Switchboard's <c>HookBuffers.MaxTotalBytes</c>). Space is reserved
        /// before reading; when it is spent an MCP or REST body is refused with 503 and <c>Retry-After</c>, a reply that
        /// would be buffered is 502, and a WebSocket closes with 1013. 0 means no limit. Default 1 GiB, minimum 0,
        /// maximum 64 GiB. Read at start: a change needs a restart.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 64 GiB.</exception>
        public long HookBufferBudgetBytes
        {
            get
            {
                return _HookBufferBudgetBytes;
            }
            set
            {
                if (value < 0 || value > 64L * 1024 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(HookBufferBudgetBytes), "HookBufferBudgetBytes must be between 0 and 64 GiB.");
                _HookBufferBudgetBytes = value;
            }
        }

        /// <summary>
        /// Time allowed for each Switchboard hook call (decision, transform, interceptor message), in milliseconds.
        /// Default 5000, minimum 100, maximum 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 100 to 60000.</exception>
        public int HookTimeoutMs
        {
            get
            {
                return _HookTimeoutMs;
            }
            set
            {
                if (value < 100 || value > 60000) throw new ArgumentOutOfRangeException(nameof(HookTimeoutMs), "HookTimeoutMs must be between 100 and 60000.");
                _HookTimeoutMs = value;
            }
        }

        private ListenerSettings _Rest = new ListenerSettings(8000);
        private NfsListenerSettings _Nfs = new NfsListenerSettings();
        private SmbListenerSettings _Smb = new SmbListenerSettings();
        private ListenerSettings _S3 = new ListenerSettings(8001);
        private ListenerSettings _Websockets = new ListenerSettings(8002);
        private ListenerSettings _McpHttp = new ListenerSettings(8003);
        private ListenerSettings _McpTcp = new ListenerSettings(8004);
        private ListenerSettings _Resp = new ListenerSettings(6379);
        private int _HookTimeoutMs = 5000;
        private long _HookBufferBudgetBytes = 1024L * 1024 * 1024;
        private S3Options _S3Protocol = new S3Options();
        private RestProtocolSettings _RestProtocol = new RestProtocolSettings();
        private McpProtocolSettings _McpProtocol = new McpProtocolSettings();
        private WebsocketProtocolSettings _WebsocketProtocol = new WebsocketProtocolSettings();
    }
}
