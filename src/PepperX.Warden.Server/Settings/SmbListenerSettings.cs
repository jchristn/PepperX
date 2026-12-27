namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Settings;

    /// <summary>
    /// Warden's SMB listener (archive/FILE_PROTOCOLS_PLAN.md FP10.1): SMB 2.0.2 to 3.1.1 over TCP. Every caller signs in as a credential
    /// or user of a tenant that turned SMB on; guests and anonymous sessions are refused. Signing is always required, and each
    /// tenant sets its encryption policy for SMB 3. Off by default (F13). Restart, unless noted.
    /// </summary>
    public class SmbListenerSettings
    {
        /// <summary>
        /// Whether the SMB listener starts. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Address the listener binds: <c>*</c> (every IPv4 address, the default), or an IP address.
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
        /// The host names clients connect to (<c>\\warden.example.com\photos</c>), shown on the dashboard's Connect page. Empty uses
        /// the machine's name. Live.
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
        /// The SMB port. 1 to 65535, default 445. Windows clients before Windows 11 24H2 connect only to 445.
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
                if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 1 and 65535.");
                _Port = value;
            }
        }

        /// <summary>
        /// Oldest dialect accepted: <c>2.0.2</c> (the default), <c>2.1</c>, <c>3.0</c>, <c>3.0.2</c>, or <c>3.1.1</c>. Sessions
        /// below 3.0 are signed but cannot be encrypted; set 3.0 to refuse them.
        /// </summary>
        /// <exception cref="ArgumentException">The value is not a dialect.</exception>
        public string MinDialect
        {
            get
            {
                return _MinDialect;
            }
            set
            {
                _MinDialect = CheckDialect(value, nameof(MinDialect));
            }
        }

        /// <summary>
        /// Newest dialect offered. Default <c>3.1.1</c>.
        /// </summary>
        /// <exception cref="ArgumentException">The value is not a dialect.</exception>
        public string MaxDialect
        {
            get
            {
                return _MaxDialect;
            }
            set
            {
                _MaxDialect = CheckDialect(value, nameof(MaxDialect));
            }
        }

        /// <summary>
        /// Most concurrent SMB connections on this replica. 1 to 65536, default 1024.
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
                if (value < 1 || value > 65536) throw new ArgumentOutOfRangeException(nameof(MaxConnections), "MaxConnections must be between 1 and 65536.");
                _MaxConnections = value;
            }
        }

        /// <summary>
        /// Whether clients see the container's snapshots as previous versions, when they may also read the snapshots
        /// (<c>SnapshotContent:Read</c>). Default true.
        /// </summary>
        public bool PreviousVersions { get; set; } = true;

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
        /// PROXY protocol (v1 and v2) from a load balancer, so the audit log, the limit on failed sign-ins, and open files show the
        /// client's address and not the load balancer's.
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

        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();
        private string _Hostname = "*";
        private List<string> _ServerHostnames = new List<string>();
        private int _Port = 445;
        private string _MinDialect = "2.0.2";
        private string _MaxDialect = "3.1.1";
        private int _MaxConnections = 1024;
        private int _NodeTimeoutMs = 30000;
        private int _NodeConnections = 64;

        private static string CheckDialect(string value, string name)
        {
            if (SmbSettings.DialectIndex(value) < 0) throw new ArgumentException(name + " must be one of " + String.Join(", ", SmbSettings.Dialects) + ".", name);
            return value.Trim();
        }
    }
}
