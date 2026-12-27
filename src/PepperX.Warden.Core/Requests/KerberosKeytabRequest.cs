namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/kerberos-realms/{realmGuid}/keytab</c>.
    /// </summary>
    public class KerberosKeytabRequest
    {
        /// <summary>
        /// The service keytab (MIT format 0x0502), base64, at most 1 MiB decoded. It must hold at least one AES key of an
        /// <c>nfs/</c> or <c>cifs/</c> principal of the realm. Replaces any keytab stored before.
        /// </summary>
        public string? KeytabBase64 { get; set; } = null;
    }
}
