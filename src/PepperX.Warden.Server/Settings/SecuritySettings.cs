namespace PepperX.Warden.Server.Settings
{
    /// <summary>
    /// Security switches.
    /// </summary>
    public class SecuritySettings
    {
        /// <summary>
        /// Whether secrets (passwords, credential secrets) are accepted over a listener without TLS. Default false.
        /// The compose stack sets it, behind its edge on a private network.
        /// </summary>
        public bool AllowSecretsWithoutTls { get; set; } = false;

        /// <summary>
        /// Whether system administrators must name a tenant with a header on tenant-scoped routes. Default true.
        /// </summary>
        public bool RequireTenantHeaderForAdmins { get; set; } = true;

        /// <summary>
        /// Whether Warden starts with missing or all-zero token or secret keys. Default false. Only for local
        /// development and the demo compose stack; a warning is logged on every start while it is true.
        /// </summary>
        public bool AllowInsecureDefaultKeys { get; set; } = false;
    }
}
