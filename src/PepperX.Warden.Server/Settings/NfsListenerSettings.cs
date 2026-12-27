namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Settings;

    /// <summary>
    /// Warden's NFS listener (archive/FILE_PROTOCOLS_PLAN.md FP9.1): NFSv3 with MOUNT and NLM, NFSv4.0, 4.1, and 4.2 on one port,
    /// RPC-with-TLS (RFC 9289) with client certificates, and RPCSEC_GSS Kerberos. Every caller authenticates as a credential
    /// or user of a tenant that turned NFS on; AUTH_SYS alone is refused. Off by default (F13). Restart, unless noted.
    /// </summary>
    public class NfsListenerSettings
    {
        /// <summary>
        /// Smallest port.
        /// </summary>
        public const int MinPort = 1;

        /// <summary>
        /// Largest port.
        /// </summary>
        public const int MaxPort = 65535;

        /// <summary>
        /// Whether the NFS listeners start. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Address the listeners bind: <c>*</c> (every IPv4 address, the default), or an IP address.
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
        /// The host names clients mount (<c>mount warden.example.com:/</c>), shown on the dashboard's Connect page. A Kerberos
        /// keytab needs an <c>nfs/</c> principal for each. Empty uses the machine's name. An NFSv3 client that is told of a failure
        /// recognizes Warden by these too: add the floating address when a load balancer without PROXY protocol hides it. Live.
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
        /// The NFS port, for NFSv3 and every NFSv4 minor version. 1 to 65535, default 2049.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65535.</exception>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = CheckPort(value, nameof(Port), false);
            }
        }

        /// <summary>
        /// The MOUNT port for NFSv3. 1 to 65535, default 20048.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65535.</exception>
        public int MountPort
        {
            get
            {
                return _MountPort;
            }
            set
            {
                _MountPort = CheckPort(value, nameof(MountPort), false);
            }
        }

        /// <summary>
        /// The NLM port for NFSv3 byte-range locks. 1 to 65535, default 32803.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65535.</exception>
        public int LockManagerPort
        {
            get
            {
                return _LockManagerPort;
            }
            set
            {
                _LockManagerPort = CheckPort(value, nameof(LockManagerPort), false);
            }
        }

        /// <summary>
        /// The NSM (network status monitor) port, where an NFSv3 client that restarted says so, and its old locks are released. 0
        /// (default) picks a free port, which clients find through rpcbind; give a fixed one, 1 to 65535, when a firewall, a port
        /// mapping, or a load balancer is in between.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 65535.</exception>
        public int NsmPort
        {
            get
            {
                return _NsmPort;
            }
            set
            {
                _NsmPort = CheckPort(value, nameof(NsmPort), true);
            }
        }

        /// <summary>
        /// Whether NSM is served over UDP too, on <see cref="NsmPort"/>. Linux clients report a restart over UDP only, so with this off
        /// the locks of a Linux NFSv3 client that crashed stay until it takes them again and lets them go, or an administrator releases
        /// them. The risk of it on: a UDP packet can carry any sender's address, so whoever can reach the port and knows a client's name
        /// and address can make this server release that client's locks, while the client believes it holds them. Turn it on only
        /// where no untrusted machine reaches the port. Default false.
        /// </summary>
        public bool EnableNsmUdp { get; set; } = false;

        /// <summary>
        /// The rpcbind port where NFSv3 clients look up MOUNT and NLM. 0 turns it off (clients mount with <c>port=</c>,
        /// <c>mountport=</c>, and <c>nolock</c>); 1 to 65535, default 111. A port under 1024 needs the privilege to bind;
        /// when the bind fails Warden logs a warning and serves without it.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 65535.</exception>
        public int RpcBindPort
        {
            get
            {
                return _RpcBindPort;
            }
            set
            {
                _RpcBindPort = CheckPort(value, nameof(RpcBindPort), true);
            }
        }

        /// <summary>
        /// Serve NFSv3 with MOUNT and NLM. Default true.
        /// </summary>
        public bool EnableV3 { get; set; } = true;

        /// <summary>
        /// Serve NFSv4.0. Default true.
        /// </summary>
        public bool EnableV40 { get; set; } = true;

        /// <summary>
        /// Serve NFSv4.1. Default true.
        /// </summary>
        public bool EnableV41 { get; set; } = true;

        /// <summary>
        /// Serve NFSv4.2. Default true.
        /// </summary>
        public bool EnableV42 { get; set; } = true;

        /// <summary>
        /// PEM file with the server certificate (and chain) for RPC-with-TLS. Needed by tenants that use client certificates.
        /// </summary>
        public string? PemCertificateFile { get; set; } = null;

        /// <summary>
        /// PEM file with the certificate's private key, or null when the certificate file holds it.
        /// </summary>
        public string? PemPrivateKeyFile { get; set; } = null;

        /// <summary>
        /// Optional PEM bundle of certificate authorities. When set, a client certificate must also chain to one of them;
        /// when null, registration on a credential is the only trust (the certificate is pinned by thumbprint).
        /// </summary>
        public string? ClientCaPemFile { get; set; } = null;

        /// <summary>
        /// Refuse every connection that does not upgrade to TLS, for every tenant. Default false: each tenant's setting
        /// decides, and a Kerberos-only tenant may mount without TLS (F7).
        /// </summary>
        public bool RequireTls { get; set; } = false;

        /// <summary>
        /// Most concurrent NFS connections on this replica. 1 to 65536, default 1024.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65536.</exception>
        public int MaxConnections
        {
            get
            {
                return _MaxConnections;
            }
            set
            {
                if (value < NfsSettings.MinConnections || value > NfsSettings.MaxConnectionsLimit) throw new ArgumentOutOfRangeException(nameof(MaxConnections), "MaxConnections must be between " + NfsSettings.MinConnections + " and " + NfsSettings.MaxConnectionsLimit + ".");
                _MaxConnections = value;
            }
        }

        /// <summary>
        /// Largest READ and WRITE offered to clients, in bytes. 65536 to 4194304, default 1048576.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 65536 to 4194304.</exception>
        public int MaxIoBytes
        {
            get
            {
                return _MaxIoBytes;
            }
            set
            {
                if (value < NfsSettings.MinIoBytes || value > NfsSettings.MaxIoBytesLimit) throw new ArgumentOutOfRangeException(nameof(MaxIoBytes), "MaxIoBytes must be between " + NfsSettings.MinIoBytes + " and " + NfsSettings.MaxIoBytesLimit + ".");
                _MaxIoBytes = value;
            }
        }

        /// <summary>
        /// How long Warden keeps a file's attributes from the node before asking again, in milliseconds. Warden's own writes
        /// refresh them at once; changes made through other replicas or protocols show after at most this long. 0 to 10000,
        /// default 1000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 10000.</exception>
        public int AttributeCacheMs
        {
            get
            {
                return _AttributeCacheMs;
            }
            set
            {
                if (value < 0 || value > 10000) throw new ArgumentOutOfRangeException(nameof(AttributeCacheMs), "AttributeCacheMs must be between 0 and 10000.");
                _AttributeCacheMs = value;
            }
        }

        /// <summary>
        /// Whether every folder has a <c>.snapshot</c> with the container's snapshots, for callers who may also read the snapshots
        /// (<c>SnapshotContent:Read</c>). It is not listed; a client opens it by name. Default true.
        /// </summary>
        public bool SnapshotDirectory { get; set; } = true;

        /// <summary>
        /// Longest wait for one node file call, in milliseconds. 1000 to 300000, default 30000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1000 to 300000.</exception>
        public int NodeTimeoutMs
        {
            get
            {
                return _NodeTimeoutMs;
            }
            set
            {
                if (value < 1000 || value > 300000) throw new ArgumentOutOfRangeException(nameof(NodeTimeoutMs), "NodeTimeoutMs must be between 1000 and 300000.");
                _NodeTimeoutMs = value;
            }
        }

        /// <summary>
        /// Pooled HTTP connections to each node for file calls. 1 to 1024, default 64.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1024.</exception>
        public int NodeConnections
        {
            get
            {
                return _NodeConnections;
            }
            set
            {
                if (value < 1 || value > 1024) throw new ArgumentOutOfRangeException(nameof(NodeConnections), "NodeConnections must be between 1 and 1024.");
                _NodeConnections = value;
            }
        }

        /// <summary>
        /// PROXY protocol (v1 and v2) from a load balancer, so audit records and the tenant check see the client's address.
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
        /// The ports this section listens on when enabled, by setting name, for the cross-listener port check.
        /// </summary>
        /// <returns>Ports.</returns>
        public List<KeyValuePair<string, int>> ListenerPorts()
        {
            List<KeyValuePair<string, int>> ports = new List<KeyValuePair<string, int>>();
            if (!Enabled) return ports;
            ports.Add(new KeyValuePair<string, int>("DataPlane.Nfs.Port", Port));
            if (EnableV3)
            {
                ports.Add(new KeyValuePair<string, int>("DataPlane.Nfs.MountPort", MountPort));
                ports.Add(new KeyValuePair<string, int>("DataPlane.Nfs.LockManagerPort", LockManagerPort));
                if (RpcBindPort > 0) ports.Add(new KeyValuePair<string, int>("DataPlane.Nfs.RpcBindPort", RpcBindPort));
                if (NsmPort > 0) ports.Add(new KeyValuePair<string, int>("DataPlane.Nfs.NsmPort", NsmPort));
            }

            return ports;
        }

        /// <summary>
        /// Whether a server certificate is configured.
        /// </summary>
        public bool TlsConfigured
        {
            get
            {
                return !String.IsNullOrWhiteSpace(PemCertificateFile);
            }
        }

        /// <summary>
        /// How long an NFSv3 client that holds locks may be silent before Warden checks whether its host still answers, in
        /// seconds; when it does not, its locks are released. NFSv4 clients have a lease instead. 0 (never) or 30 to 86400, default
        /// 600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is neither 0 nor 30 to 86400.</exception>
        public int LockClientTimeoutSeconds
        {
            get
            {
                return _LockClientTimeoutSeconds;
            }
            set
            {
                if (value != 0 && (value < 30 || value > 86400)) throw new ArgumentOutOfRangeException(nameof(LockClientTimeoutSeconds), "LockClientTimeoutSeconds must be 0, or between 30 and 86400.");
                _LockClientTimeoutSeconds = value;
            }
        }

        private int _LockClientTimeoutSeconds = 600;
        private string _Hostname = "*";
        private List<string> _ServerHostnames = new List<string>();
        private int _Port = 2049;
        private int _MountPort = 20048;
        private int _LockManagerPort = 32803;
        private int _RpcBindPort = 111;
        private int _NsmPort = 0;
        private int _MaxConnections = 1024;
        private int _MaxIoBytes = 1048576;
        private int _AttributeCacheMs = 1000;
        private int _NodeTimeoutMs = 30000;
        private int _NodeConnections = 64;
        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();

        private static int CheckPort(int value, string name, bool allowZero)
        {
            int min = allowZero ? 0 : MinPort;
            if (value < min || value > MaxPort) throw new ArgumentOutOfRangeException(name, name + " must be between " + min + " and " + MaxPort + ".");
            return value;
        }
    }
}
