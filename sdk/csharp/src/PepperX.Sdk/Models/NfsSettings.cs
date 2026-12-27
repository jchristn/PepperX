namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// The <c>Nfs</c> block of the settings response, without the file handle secret, which the server never shows.
    /// </summary>
    public class NfsSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the NFS listeners run (<c>Nfs.Enabled</c>).
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Address the listeners bind, <c>*</c> for every IPv4 address (<c>Nfs.Hostname</c>).
        /// </summary>
        public string Hostname { get; set; } = "*";

        /// <summary>
        /// The port of NFSv3 and every NFSv4 minor version (<c>Nfs.Port</c>).
        /// </summary>
        public int Port { get; set; } = 2049;

        /// <summary>
        /// The MOUNT port, for NFSv3 clients (<c>Nfs.MountPort</c>).
        /// </summary>
        public int MountPort { get; set; } = 20048;

        /// <summary>
        /// The NLM (lock manager) port, for NFSv3 clients (<c>Nfs.LockManagerPort</c>).
        /// </summary>
        public int LockManagerPort { get; set; } = 32803;

        /// <summary>
        /// The rpcbind (portmapper) port, for NFSv3 clients. 0 when it is off (<c>Nfs.RpcBindPort</c>).
        /// </summary>
        public int RpcBindPort { get; set; } = 111;

        /// <summary>
        /// The status monitor (NSM) port, where an NFSv3 client that restarted says so. 0 picks a free port (<c>Nfs.NsmPort</c>).
        /// </summary>
        public int NsmPort { get; set; } = 0;

        /// <summary>
        /// Whether that is heard over UDP too. Such a message can be forged, and releases the client's locks
        /// (<c>Nfs.EnableNsmUdp</c>).
        /// </summary>
        public bool EnableNsmUdp { get; set; } = false;

        /// <summary>
        /// Names and addresses clients mount by; NFSv3 clients are told that these restarted (<c>Nfs.ServerHostnames</c>).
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
        /// Whether NFSv3 is served, with MOUNT and NLM (<c>Nfs.EnableV3</c>).
        /// </summary>
        public bool EnableV3 { get; set; } = true;

        /// <summary>
        /// Whether NFSv4.0 is served (<c>Nfs.EnableV40</c>).
        /// </summary>
        public bool EnableV40 { get; set; } = true;

        /// <summary>
        /// Whether NFSv4.1 is served (<c>Nfs.EnableV41</c>).
        /// </summary>
        public bool EnableV41 { get; set; } = true;

        /// <summary>
        /// Whether NFSv4.2 is served (<c>Nfs.EnableV42</c>).
        /// </summary>
        public bool EnableV42 { get; set; } = true;

        /// <summary>
        /// RPC-with-TLS (<c>Nfs.Tls</c>).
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
        /// Seconds clients have to reclaim their locks after a controller fails (<c>Nfs.GracePeriodSeconds</c>).
        /// </summary>
        public int GracePeriodSeconds { get; set; } = 90;

        /// <summary>
        /// Whether every folder has a hidden <c>.snapshot</c> with the container's snapshots (<c>Nfs.SnapshotDirectory</c>).
        /// </summary>
        public bool SnapshotDirectory { get; set; } = true;

        /// <summary>
        /// Most connections at once (<c>Nfs.MaxConnections</c>).
        /// </summary>
        public int MaxConnections { get; set; } = 1024;

        /// <summary>
        /// Largest read and write offered to clients, in bytes (<c>Nfs.MaxIoBytes</c>).
        /// </summary>
        public int MaxIoBytes { get; set; } = 1048576;

        /// <summary>
        /// PROXY protocol from a load balancer (<c>Nfs.ProxyProtocol</c>).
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

        private List<string> _ServerHostnames = new List<string>();
        private NfsTlsSettings _Tls = new NfsTlsSettings();
        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NfsSettings()
        {
        }

        #endregion
    }
}
