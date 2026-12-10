namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// One PepperX node in <see cref="BackendSettings.Nodes"/>: a name, a host, and per-surface ports. A port left at 0
    /// takes the port of the same name in <see cref="BackendSettings"/>, so nodes on their own hosts need only a name
    /// and a host, and nodes sharing one host (several processes on one machine) give each surface its own port.
    /// </summary>
    public class BackendNode
    {
        /// <summary>
        /// Longest node name: 32 characters.
        /// </summary>
        public const int MaxNameLength = 32;

        /// <summary>
        /// The node's name, its ID in the proxy API (<c>/v1.0/proxy/nodes/{nodeId}</c>) and in node drains, and the
        /// suffix of its origin identifiers (<c>node-rest@{name}</c>). 1 to 32 lowercase letters, digits, and hyphens,
        /// starting and ending with a letter or digit. Unique within the list. Required; empty until set.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        /// <exception cref="ArgumentException">The value is not a valid name.</exception>
        public string Name
        {
            get
            {
                return _Name;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Name));
                string name = value.Trim();
                if (!IsValidName(name)) throw new ArgumentException("Name must be 1 to " + MaxNameLength + " lowercase letters, digits, and hyphens, starting and ending with a letter or digit.", nameof(Name));
                _Name = name;
            }
        }

        /// <summary>
        /// The node's host name or address. Required; empty until set. Unlike <see cref="BackendSettings.NodeHostname"/>,
        /// a name here is one node: it is not expanded to every address it resolves to.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value.Trim();
            }
        }

        /// <summary>
        /// The node's REST port, or 0 (the default) for <see cref="BackendSettings.RestPort"/>. Maximum 65535.
        /// </summary>
        public int RestPort { get { return _RestPort; } set { _RestPort = CheckPort(value, nameof(RestPort)); } }

        /// <summary>
        /// The node's S3 port, or 0 (the default) for <see cref="BackendSettings.S3Port"/>. Maximum 65535.
        /// </summary>
        public int S3Port { get { return _S3Port; } set { _S3Port = CheckPort(value, nameof(S3Port)); } }

        /// <summary>
        /// The node's WebSockets port, or 0 (the default) for <see cref="BackendSettings.WebsocketsPort"/>. Maximum
        /// 65535.
        /// </summary>
        public int WebsocketsPort { get { return _WebsocketsPort; } set { _WebsocketsPort = CheckPort(value, nameof(WebsocketsPort)); } }

        /// <summary>
        /// The node's MCP over HTTP port, or 0 (the default) for <see cref="BackendSettings.McpHttpPort"/>. Maximum
        /// 65535.
        /// </summary>
        public int McpHttpPort { get { return _McpHttpPort; } set { _McpHttpPort = CheckPort(value, nameof(McpHttpPort)); } }

        /// <summary>
        /// The node's MCP over TCP port, or 0 (the default) for <see cref="BackendSettings.McpTcpPort"/>. Maximum 65535.
        /// </summary>
        public int McpTcpPort { get { return _McpTcpPort; } set { _McpTcpPort = CheckPort(value, nameof(McpTcpPort)); } }

        /// <summary>
        /// The node's RESP port, or 0 (the default) for <see cref="BackendSettings.RespPort"/>. Maximum 65535.
        /// </summary>
        public int RespPort { get { return _RespPort; } set { _RespPort = CheckPort(value, nameof(RespPort)); } }

        private string _Name = String.Empty;
        private string _Hostname = String.Empty;
        private int _RestPort = 0;
        private int _S3Port = 0;
        private int _WebsocketsPort = 0;
        private int _McpHttpPort = 0;
        private int _McpTcpPort = 0;
        private int _RespPort = 0;

        /// <summary>
        /// Whether a value is a valid node name: 1 to <see cref="MaxNameLength"/> lowercase ASCII letters, digits, and
        /// hyphens, starting and ending with a letter or digit.
        /// </summary>
        /// <param name="name">The value.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidName(string? name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > MaxNameLength) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool alphanumeric = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (alphanumeric) continue;
                if (c != '-' || i == 0 || i == name.Length - 1) return false;
            }

            return true;
        }

        /// <summary>
        /// A copy with every port that is 0 replaced by the port of the same name in <paramref name="backend"/>.
        /// </summary>
        /// <param name="backend">The backend settings the defaults come from.</param>
        /// <returns>A new node. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="backend"/> is null.</exception>
        public BackendNode Resolve(BackendSettings backend)
        {
            ArgumentNullException.ThrowIfNull(backend);
            BackendNode resolved = new BackendNode();
            resolved._Name = _Name;
            resolved._Hostname = _Hostname;
            resolved._RestPort = _RestPort != 0 ? _RestPort : backend.RestPort;
            resolved._S3Port = _S3Port != 0 ? _S3Port : backend.S3Port;
            resolved._WebsocketsPort = _WebsocketsPort != 0 ? _WebsocketsPort : backend.WebsocketsPort;
            resolved._McpHttpPort = _McpHttpPort != 0 ? _McpHttpPort : backend.McpHttpPort;
            resolved._McpTcpPort = _McpTcpPort != 0 ? _McpTcpPort : backend.McpTcpPort;
            resolved._RespPort = _RespPort != 0 ? _RespPort : backend.RespPort;
            return resolved;
        }

        private static int CheckPort(int value, string name)
        {
            if (value < 0 || value > 65535) throw new ArgumentOutOfRangeException(name, name + " must be 0 (the backend default) or between 1 and 65535.");
            return value;
        }
    }
}
