namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// NFS on a controller (archive/FILE_PROTOCOLS_PLAN.md "Settings", design/files/DX.md "Settings: controller"). One listener serves
    /// NFSv3 and every enabled NFSv4 minor version (F4, F13); MOUNT and NLM listen on their own ports for NFSv3. Every field is
    /// clamped on assignment. Everything except <see cref="GracePeriodSeconds"/> and <see cref="SnapshotDirectory"/> is read when the controller starts.
    /// </summary>
    public class NfsSettings
    {
        #region Public-Members

        /// <summary>
        /// Smallest <see cref="GracePeriodSeconds"/>, in seconds.
        /// </summary>
        public const int MinGracePeriodSeconds = 15;

        /// <summary>
        /// Largest <see cref="GracePeriodSeconds"/>, in seconds.
        /// </summary>
        public const int MaxGracePeriodSeconds = 600;

        /// <summary>
        /// Smallest port.
        /// </summary>
        public const int MinPort = 1;

        /// <summary>
        /// Largest port.
        /// </summary>
        public const int MaxPort = 65535;

        /// <summary>
        /// Smallest <see cref="MaxConnections"/>.
        /// </summary>
        public const int MinConnections = 1;

        /// <summary>
        /// Largest <see cref="MaxConnections"/>.
        /// </summary>
        public const int MaxConnectionsLimit = 65536;

        /// <summary>
        /// Smallest <see cref="MaxIoBytes"/>: 64 KiB.
        /// </summary>
        public const int MinIoBytes = 65536;

        /// <summary>
        /// Largest <see cref="MaxIoBytes"/>: 4 MiB.
        /// </summary>
        public const int MaxIoBytesLimit = 4194304;

        /// <summary>
        /// Length of <see cref="FileHandleSecret"/> in bytes once decoded.
        /// </summary>
        public const int FileHandleSecretBytes = 32;

        /// <summary>
        /// Whether the NFS listeners start. Default false (F13: every file protocol is off until enabled). Restart.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Address the listeners bind: <c>*</c> (every IPv4 address, the default), or an IP address. Restart.
        /// </summary>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                _Hostname = String.IsNullOrWhiteSpace(value) ? "*" : value.Trim();
            }
        }

        /// <summary>
        /// The single NFS port that serves NFSv3 and every enabled NFSv4 minor version. 1 to 65535, default 2049. Restart.
        /// </summary>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = Math.Clamp(value, MinPort, MaxPort);
            }
        }

        /// <summary>
        /// The MOUNT protocol port, used by NFSv3 clients (<c>mountport=</c>). 1 to 65535, default 20048. Restart.
        /// </summary>
        public int MountPort
        {
            get
            {
                return _MountPort;
            }
            set
            {
                _MountPort = Math.Clamp(value, MinPort, MaxPort);
            }
        }

        /// <summary>
        /// The NLM (network lock manager) port, used by NFSv3 clients for byte-range locks. 1 to 65535, default 32803. Restart.
        /// </summary>
        public int LockManagerPort
        {
            get
            {
                return _LockManagerPort;
            }
            set
            {
                _LockManagerPort = Math.Clamp(value, MinPort, MaxPort);
            }
        }

        /// <summary>
        /// The NSM (network status monitor) port, where an NFSv3 client that restarted says so, and its old locks are released. 0
        /// (default) picks a free port, which clients find through rpcbind; give a fixed one, 1 to 65535, when a firewall, a port
        /// mapping, or a load balancer is in between. Restart.
        /// </summary>
        public int NsmPort
        {
            get
            {
                return _NsmPort;
            }
            set
            {
                _NsmPort = Math.Clamp(value, 0, MaxPort);
            }
        }

        /// <summary>
        /// Whether NSM is served over UDP too, on <see cref="NsmPort"/>. Linux clients report a restart over UDP only, so with this off
        /// the locks of a Linux NFSv3 client that crashed stay until it takes them again and lets them go, or an administrator releases
        /// them. The risk of it on: a UDP packet can carry any sender's address, so whoever can reach the port and knows a client's name
        /// and address can make this server release that client's locks, while the client believes it holds them. Turn it on only
        /// where no untrusted machine reaches the port. Default false. Restart.
        /// </summary>
        public bool EnableNsmUdp { get; set; } = false;

        /// <summary>
        /// Host names and addresses that clients mount this cluster by, besides the address a client's connection shows. An NFSv3
        /// client that is told of a failure recognizes the server by them: list the floating address when a load balancer or a port
        /// mapping without PROXY protocol hides it. Linux knows a server by its address, not its name. Default empty. Live.
        /// </summary>
        public List<string> ServerHostnames
        {
            get
            {
                return _ServerHostnames;
            }
            set
            {
                _ServerHostnames = value ?? new List<string>();
            }
        }

        /// <summary>
        /// The rpcbind (portmapper) port, where NFSv3 clients look up the MOUNT and NLM ports and Linux's lock manager finds
        /// NLM. 0 turns it off (clients then mount with <c>port=</c>, <c>mountport=</c>, and <c>nolock</c>); 1 to 65535,
        /// default 111, the standard port. A port under 1024 needs the privilege to bind it; when the bind fails the node
        /// logs a warning and serves without it. Leave it off when the host runs its own rpcbind. Restart.
        /// </summary>
        public int RpcBindPort
        {
            get
            {
                return _RpcBindPort;
            }
            set
            {
                _RpcBindPort = Math.Clamp(value, 0, MaxPort);
            }
        }

        /// <summary>
        /// Serve NFSv3 (with MOUNT and NLM). Default true. Restart.
        /// </summary>
        public bool EnableV3 { get; set; } = true;

        /// <summary>
        /// Serve NFSv4.0. Default true. Restart.
        /// </summary>
        public bool EnableV40 { get; set; } = true;

        /// <summary>
        /// Serve NFSv4.1. Default true. Restart.
        /// </summary>
        public bool EnableV41 { get; set; } = true;

        /// <summary>
        /// Serve NFSv4.2. Default true. Restart.
        /// </summary>
        public bool EnableV42 { get; set; } = true;

        /// <summary>
        /// Whether every folder has a <c>.snapshot</c> folder with its read-only snapshots. It opens by name and is not listed.
        /// Live.
        /// </summary>
        public bool SnapshotDirectory { get; set; } = true;

        /// <summary>
        /// The secret NFS filehandles are authenticated with, base64 of <see cref="FileHandleSecretBytes"/> bytes. Null (the
        /// default) generates one on first start and keeps it in the metadata database, so every controller of a cluster issues
        /// and accepts the same handles and they survive restarts. Set it only from the environment
        /// (<c>PEPPERX_NFS_FILE_HANDLE_SECRET</c>); it is never shown by the settings API. Restart.
        /// </summary>
        [JsonIgnore]
        public string? FileHandleSecret { get; set; } = null;

        /// <summary>
        /// RPC-with-TLS (RFC 9289): encryption in transit, without identity mapping on a node. Restart.
        /// </summary>
        public NfsTlsSettings Tls
        {
            get
            {
                return _Tls;
            }
            set
            {
                _Tls = value ?? new NfsTlsSettings();
            }
        }

        /// <summary>
        /// How long the cluster stays in an NFS grace period after a controller holding NFS state fails (its lease of
        /// <c>Files.LockLeaseSeconds</c> lapsed), in seconds. During it every controller refuses new opens and locks
        /// (<c>NFS4ERR_GRACE</c>) and accepts reclaims of exactly the state the failed controller's clients held (RFC 7530 9.6.2,
        /// RFC 8881 8.4.2); afterwards whatever was not reclaimed is released. RFC 7530 asks for at least the NFS lease time.
        /// 15 to 600, default 90. Live (grace periods begun afterwards).
        /// </summary>
        public int GracePeriodSeconds
        {
            get
            {
                return _GracePeriodSeconds;
            }
            set
            {
                _GracePeriodSeconds = Math.Clamp(value, MinGracePeriodSeconds, MaxGracePeriodSeconds);
            }
        }

        /// <summary>
        /// Most concurrent NFS connections on this controller. 1 to 65536, default 1024. Restart.
        /// </summary>
        public int MaxConnections
        {
            get
            {
                return _MaxConnections;
            }
            set
            {
                _MaxConnections = Math.Clamp(value, MinConnections, MaxConnectionsLimit);
            }
        }

        /// <summary>
        /// Largest READ and WRITE the server offers clients (<c>rsize</c> and <c>wsize</c>), in bytes. 65536 to 4194304, default
        /// 1048576. Restart.
        /// </summary>
        public int MaxIoBytes
        {
            get
            {
                return _MaxIoBytes;
            }
            set
            {
                _MaxIoBytes = Math.Clamp(value, MinIoBytes, MaxIoBytesLimit);
            }
        }

        /// <summary>
        /// PROXY protocol (v1 and v2) from a load balancer, so exports' client networks, logs, and analytics see the client's
        /// address. Restart.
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

        #endregion

        #region Private-Members

        private string _Hostname = "*";
        private int _Port = 2049;
        private int _MountPort = 20048;
        private int _LockManagerPort = 32803;
        private int _RpcBindPort = 111;
        private int _NsmPort = 0;
        private List<string> _ServerHostnames = new List<string>();
        private int _GracePeriodSeconds = 90;
        private int _MaxConnections = 1024;
        private int _MaxIoBytes = 1048576;
        private NfsTlsSettings _Tls = new NfsTlsSettings();
        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public NfsSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The configured filehandle secret decoded, or null when none is configured.
        /// </summary>
        /// <returns>The secret bytes, or null.</returns>
        /// <exception cref="FormatException">The secret is not base64 of <see cref="FileHandleSecretBytes"/> bytes.</exception>
        public byte[]? DecodeFileHandleSecret()
        {
            if (String.IsNullOrWhiteSpace(FileHandleSecret)) return null;
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(FileHandleSecret.Trim());
            }
            catch (FormatException)
            {
                throw new FormatException("PEPPERX_NFS_FILE_HANDLE_SECRET must be " + FileHandleSecretBytes + " bytes in base64 (44 characters); it is not base64. Generate one with: openssl rand -base64 32");
            }
            if (bytes.Length != FileHandleSecretBytes)
            {
                throw new FormatException("PEPPERX_NFS_FILE_HANDLE_SECRET must be " + FileHandleSecretBytes + " bytes in base64 (44 characters); it is " + bytes.Length + " bytes. Generate one with: openssl rand -base64 32");
            }
            return bytes;
        }

        /// <summary>
        /// Validate the section. Ports and limits are clamped on assignment; what remains are combinations that cannot start.
        /// Checks that need the other sections (a port another listener uses) are made by <see cref="PepperXSettings"/>.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            if (!_ProxyProtocol.Validate("Nfs.ProxyProtocol", out error)) return false;
            foreach (string name in _ServerHostnames)
            {
                if (IsServerHostname(name)) continue;
                error = "Nfs.ServerHostnames: '" + name + "' is not a host name or an IP address.";
                return false;
            }
            if (!Enabled) return true;
            if (!EnableV3 && !EnableV40 && !EnableV41 && !EnableV42)
            {
                error = "Nfs.Enabled is true, but every NFS version is off. Enable at least one of Nfs.EnableV3, EnableV40, EnableV41, EnableV42.";
                return false;
            }
            if (_Port == _MountPort || (EnableV3 && (_Port == _LockManagerPort || _MountPort == _LockManagerPort)))
            {
                error = "Nfs.Port, Nfs.MountPort, and Nfs.LockManagerPort must be three different ports.";
                return false;
            }
            if (EnableV3 && _RpcBindPort != 0 && (_RpcBindPort == _Port || _RpcBindPort == _MountPort || _RpcBindPort == _LockManagerPort))
            {
                error = "Nfs.RpcBindPort must differ from Nfs.Port, Nfs.MountPort, and Nfs.LockManagerPort (or be 0 to turn rpcbind off).";
                return false;
            }
            if (EnableV3 && _NsmPort != 0 && (_NsmPort == _Port || _NsmPort == _MountPort || _NsmPort == _LockManagerPort || _NsmPort == _RpcBindPort))
            {
                error = "Nfs.NsmPort must differ from the other NFS ports (or be 0 to pick a free one).";
                return false;
            }
            if (!_Tls.Validate(out error)) return false;
            try
            {
                DecodeFileHandleSecret();
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return false;
            }
            return true;
        }

        /// <summary>
        /// The ports this section listens on when enabled, by setting name, for the cross-listener port check.
        /// </summary>
        /// <returns>Setting name and port pairs.</returns>
        public List<KeyValuePair<string, int>> ListenerPorts()
        {
            List<KeyValuePair<string, int>> ports = new List<KeyValuePair<string, int>>();
            if (!Enabled) return ports;
            ports.Add(new KeyValuePair<string, int>("Nfs.Port", _Port));
            if (EnableV3)
            {
                ports.Add(new KeyValuePair<string, int>("Nfs.MountPort", _MountPort));
                ports.Add(new KeyValuePair<string, int>("Nfs.LockManagerPort", _LockManagerPort));
                if (_RpcBindPort != 0) ports.Add(new KeyValuePair<string, int>("Nfs.RpcBindPort", _RpcBindPort));
                if (_NsmPort != 0) ports.Add(new KeyValuePair<string, int>("Nfs.NsmPort", _NsmPort));
            }
            return ports;
        }

        /// <summary>
        /// Whether a value can be <see cref="Hostname"/>: blank or <c>*</c> (every IPv4 address), an IP address, or a host name.
        /// The name is not resolved here.
        /// </summary>
        /// <param name="hostname">Value.</param>
        /// <returns>True when it can.</returns>
        public static bool IsListenHostname(string? hostname)
        {
            if (String.IsNullOrWhiteSpace(hostname)) return true;
            string value = hostname.Trim();
            return value == "*" || value == "+" || Uri.CheckHostName(value) != UriHostNameType.Unknown;
        }

        /// <summary>
        /// Whether a value is one <see cref="ServerHostnames"/> can hold: a host name or an IP address.
        /// </summary>
        /// <param name="name">Value.</param>
        /// <returns>True when it is.</returns>
        public static bool IsServerHostname(string? name)
        {
            return !String.IsNullOrWhiteSpace(name) && Uri.CheckHostName(name.Trim()) != UriHostNameType.Unknown;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public NfsSettings Clone()
        {
            return new NfsSettings
            {
                Enabled = Enabled,
                Hostname = _Hostname,
                Port = _Port,
                MountPort = _MountPort,
                LockManagerPort = _LockManagerPort,
                RpcBindPort = _RpcBindPort,
                NsmPort = _NsmPort,
                EnableNsmUdp = EnableNsmUdp,
                ServerHostnames = new List<string>(_ServerHostnames),
                EnableV3 = EnableV3,
                EnableV40 = EnableV40,
                EnableV41 = EnableV41,
                EnableV42 = EnableV42,
                FileHandleSecret = FileHandleSecret,
                Tls = _Tls.Clone(),
                GracePeriodSeconds = _GracePeriodSeconds,
                SnapshotDirectory = SnapshotDirectory,
                MaxConnections = _MaxConnections,
                MaxIoBytes = _MaxIoBytes,
                ProxyProtocol = new ProxyProtocolSettings
                {
                    Enabled = _ProxyProtocol.Enabled,
                    TrustedProxies = new List<string>(_ProxyProtocol.TrustedProxies),
                    HeaderTimeoutMs = _ProxyProtocol.HeaderTimeoutMs
                }
            };
        }

        #endregion
    }
}
