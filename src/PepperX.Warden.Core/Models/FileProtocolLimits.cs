namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// What the system administrator lets tenants enable for file protocols (<c>Files.AllowedNfsMethods</c> and
    /// <c>Files.AllowedSmbMethods</c> in <c>warden.json</c>) and whether the listeners run, so a tenant administrator sees why a choice is unavailable.
    /// </summary>
    public class FileProtocolLimits
    {
        /// <summary>
        /// Whether Warden's NFS listener is enabled (<c>DataPlane.Nfs.Enabled</c>). Tenants may save settings either way.
        /// </summary>
        public bool NfsListening { get; set; } = false;

        /// <summary>
        /// NFS methods tenants may allow or require.
        /// </summary>
        public List<NfsAuthMethodEnum> AllowedNfsMethods { get; set; } = new List<NfsAuthMethodEnum>();

        /// <summary>
        /// The host names NFS clients mount, which a Kerberos keytab needs <c>nfs/</c> principals for.
        /// </summary>
        public List<string> NfsHostnames { get; set; } = new List<string>();

        /// <summary>
        /// The NFS port.
        /// </summary>
        public int NfsPort { get; set; } = 0;

        /// <summary>
        /// Whether Warden's SMB listener is enabled (<c>DataPlane.Smb.Enabled</c>). Tenants may save settings either way.
        /// </summary>
        public bool SmbListening { get; set; } = false;

        /// <summary>
        /// SMB methods tenants may turn on.
        /// </summary>
        public List<SmbAuthMethodEnum> AllowedSmbMethods { get; set; } = new List<SmbAuthMethodEnum>();

        /// <summary>
        /// Whether this version of Warden can accept Kerberos tickets over SMB. False until OpenCIFS 0.4.0 is used, whatever
        /// <see cref="AllowedSmbMethods"/> lists.
        /// </summary>
        public bool SmbKerberosAvailable { get; set; } = false;

        /// <summary>
        /// The host names SMB clients connect to.
        /// </summary>
        public List<string> SmbHostnames { get; set; } = new List<string>();

        /// <summary>
        /// The SMB port. Windows clients can use only 445.
        /// </summary>
        public int SmbPort { get; set; } = 0;

        /// <summary>
        /// The oldest SMB dialect accepted (<c>2.0.2</c>, <c>3.0</c>). Below 3.0, sessions can be signed but not encrypted.
        /// </summary>
        public string SmbMinDialect { get; set; } = String.Empty;
    }
}
