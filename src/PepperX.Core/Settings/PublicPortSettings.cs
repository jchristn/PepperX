namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// The ports clients connect to, where they differ from the ports the listeners bind: a container's published ports, or
    /// a load balancer's. They change only the addresses PepperX reports, which the dashboard's Connect page shows; no
    /// listener binds them. 0, the default, means the listener's own port.
    /// </summary>
    public class PublicPortSettings
    {
        #region Public-Members

        /// <summary>REST. 0 to 65535, default 0 (<c>Rest.Port</c>).</summary>
        public int Rest { get { return _Rest; } set { _Rest = Check(value, nameof(Rest)); } }

        /// <summary>S3. 0 to 65535, default 0 (<c>S3.Port</c>).</summary>
        public int S3 { get { return _S3; } set { _S3 = Check(value, nameof(S3)); } }

        /// <summary>RESP. 0 to 65535, default 0 (<c>Resp.Port</c>).</summary>
        public int Resp { get { return _Resp; } set { _Resp = Check(value, nameof(Resp)); } }

        /// <summary>WebSockets. 0 to 65535, default 0 (<c>Websocket.Port</c>).</summary>
        public int Websocket { get { return _Websocket; } set { _Websocket = Check(value, nameof(Websocket)); } }

        /// <summary>MCP over HTTP. 0 to 65535, default 0 (<c>Mcp.HttpPort</c>).</summary>
        public int McpHttp { get { return _McpHttp; } set { _McpHttp = Check(value, nameof(McpHttp)); } }

        /// <summary>NFS. 0 to 65535, default 0 (<c>Nfs.Port</c>).</summary>
        public int Nfs { get { return _Nfs; } set { _Nfs = Check(value, nameof(Nfs)); } }

        /// <summary>MOUNT, for NFSv3. 0 to 65535, default 0 (<c>Nfs.MountPort</c>).</summary>
        public int NfsMount { get { return _NfsMount; } set { _NfsMount = Check(value, nameof(NfsMount)); } }

        /// <summary>SMB. 0 to 65535, default 0 (<c>Smb.Port</c>).</summary>
        public int Smb { get { return _Smb; } set { _Smb = Check(value, nameof(Smb)); } }

        #endregion

        #region Private-Members

        private int _Rest = 0;
        private int _S3 = 0;
        private int _Resp = 0;
        private int _Websocket = 0;
        private int _McpHttp = 0;
        private int _Nfs = 0;
        private int _NfsMount = 0;
        private int _Smb = 0;

        #endregion

        #region Private-Methods

        private static int Check(int value, string name)
        {
            if (value < 0 || value > 65535) throw new ArgumentOutOfRangeException(name, "PublicPorts." + name + " must be between 0 and 65535.");
            return value;
        }

        #endregion
    }
}
