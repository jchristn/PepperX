namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A Kerberos realm a tenant registered for NFS (and, with FP10, SMB): its KDCs, the service keytab Warden accepts tickets
    /// with (encrypted at rest like credential secrets), and the rule that maps principals to users (archive/FILE_PROTOCOLS_PLAN.md
    /// "Kerberos per tenant", FP9.2a). A realm belongs to one tenant in the whole system, so a ticket's realm names its tenant.
    /// </summary>
    public class KerberosRealm
    {
        /// <summary>
        /// Identifier, a PrettyId with the <c>krb_</c> prefix.
        /// </summary>
        public string Id { get; set; } = IdGenerator.KerberosRealmId();

        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Realm name in upper case, such as <c>CORP.EXAMPLE</c>. Unique in the system.
        /// </summary>
        public string Realm { get; set; } = String.Empty;

        /// <summary>
        /// KDC addresses (<c>host</c> or <c>host:port</c>), shown in the Connect page's client instructions. Warden accepts
        /// tickets with the keytab alone and never contacts a KDC.
        /// </summary>
        public List<string> Kdcs
        {
            get
            {
                return _Kdcs;
            }
            set
            {
                _Kdcs = value ?? new List<string>();
            }
        }

        /// <summary>
        /// How principals without an explicit mapping become users.
        /// </summary>
        public PrincipalMappingRuleEnum MappingRule { get; set; } = PrincipalMappingRuleEnum.Explicit;

        /// <summary>
        /// Email domain for <see cref="PrincipalMappingRuleEnum.NameAtDomain"/>, such as <c>example.com</c>.
        /// </summary>
        public string? MappingDomain { get; set; } = null;

        /// <summary>
        /// The service keytab, MIT format, base64, encrypted with <c>Auth.SecretEncryptionKey</c>. Never returned.
        /// </summary>
        [JsonIgnore]
        public string? KeytabEncrypted { get; set; } = null;

        /// <summary>
        /// Whether a keytab is stored.
        /// </summary>
        public bool HasKeytab
        {
            get
            {
                return !String.IsNullOrEmpty(KeytabEncrypted);
            }
        }

        /// <summary>
        /// The stored keytab's entries, without keys.
        /// </summary>
        public List<KerberosKeytabEntry> KeytabEntries
        {
            get
            {
                return _KeytabEntries;
            }
            set
            {
                _KeytabEntries = value ?? new List<KerberosKeytabEntry>();
            }
        }

        /// <summary>
        /// When the keytab was uploaded, UTC, or null.
        /// </summary>
        public DateTime? KeytabUploadedUtc { get; set; } = null;

        /// <summary>
        /// Whether tickets of the realm are accepted.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last change, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        private List<string> _Kdcs = new List<string>();
        private List<KerberosKeytabEntry> _KeytabEntries = new List<KerberosKeytabEntry>();
    }
}
