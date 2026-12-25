namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A Kerberos realm registered by a tenant, with the entries of its service keytab (the keytab itself is never
    /// returned).
    /// </summary>
    public class WardenKerberosRealm
    {
        #region Public-Members

        /// <summary>
        /// Realm ID (<c>krb_...</c>).
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Realm name, upper case, for example <c>CORP.EXAMPLE</c>.
        /// </summary>
        public string Realm { get; set; } = String.Empty;

        /// <summary>
        /// Key distribution centers. Never null.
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
        /// How principals without an explicit mapping find their user.
        /// </summary>
        public WardenPrincipalMappingRuleEnum MappingRule { get; set; } = WardenPrincipalMappingRuleEnum.Explicit;

        /// <summary>
        /// Email domain for <see cref="WardenPrincipalMappingRuleEnum.NameAtDomain"/>, or null.
        /// </summary>
        public string? MappingDomain { get; set; } = null;

        /// <summary>
        /// Whether a service keytab is uploaded.
        /// </summary>
        public bool HasKeytab { get; set; } = false;

        /// <summary>
        /// The keytab's entries. Never null.
        /// </summary>
        public List<WardenKerberosKeytabEntry> KeytabEntries
        {
            get
            {
                return _KeytabEntries;
            }
            set
            {
                _KeytabEntries = value ?? new List<WardenKerberosKeytabEntry>();
            }
        }

        /// <summary>
        /// When the keytab was uploaded, UTC, or null.
        /// </summary>
        public DateTime? KeytabUploadedUtc { get; set; } = null;

        /// <summary>
        /// Whether the realm is accepted.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Private-Members

        private List<string> _Kdcs = new List<string>();
        private List<WardenKerberosKeytabEntry> _KeytabEntries = new List<WardenKerberosKeytabEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenKerberosRealm()
        {
        }

        #endregion
    }
}
