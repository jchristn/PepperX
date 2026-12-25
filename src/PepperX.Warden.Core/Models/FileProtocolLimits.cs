namespace PepperX.Warden.Core.Models
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// What the system administrator lets tenants enable for file protocols (<c>Files.AllowedNfsMethods</c> in
    /// <c>warden.json</c>) and whether the listener runs, so a tenant administrator sees why a choice is unavailable.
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
    }
}
