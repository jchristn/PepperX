namespace PepperX.Warden.Core.Security
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// One access key in <see cref="AccessKeyCache"/> (UT-05): the credential (with its secret still encrypted), its
    /// owner, its tenant, and the tenant's account, all active when they were loaded, and the authorization versions
    /// they were loaded under. The secret is never held in plain text; a hit still checks the presented secret or
    /// signature against the credential.
    /// </summary>
    public sealed class CachedAccessKey
    {
        /// <summary>
        /// The access key. Never null.
        /// </summary>
        public string AccessKey { get; }

        /// <summary>
        /// The credential. Never null.
        /// </summary>
        public Credential Credential { get; }

        /// <summary>
        /// The credential's owner. Never null.
        /// </summary>
        public User Owner { get; }

        /// <summary>
        /// The credential's tenant. Never null.
        /// </summary>
        public Tenant Tenant { get; }

        /// <summary>
        /// The tenant's account, or null when the tenant has none.
        /// </summary>
        public Account? Account { get; }

        /// <summary>
        /// The tenant's authorization version when the entry was loaded.
        /// </summary>
        public long TenantVersion { get; set; } = 0;

        /// <summary>
        /// The global authorization version when the entry was loaded.
        /// </summary>
        public long GlobalVersion { get; set; } = 0;

        /// <summary>
        /// When the entry was stored (UTC).
        /// </summary>
        public DateTime CachedUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// When the entry stops being used (UTC), whatever the versions say.
        /// </summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// The tenant the entry belongs to.
        /// </summary>
        public string TenantId
        {
            get
            {
                return Credential.TenantId;
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="credential">Credential.</param>
        /// <param name="owner">Owner.</param>
        /// <param name="tenant">Tenant.</param>
        /// <param name="account">Account, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public CachedAccessKey(string accessKey, Credential credential, User owner, Tenant tenant, Account? account)
        {
            ArgumentException.ThrowIfNullOrEmpty(accessKey);
            AccessKey = accessKey;
            Credential = credential ?? throw new ArgumentNullException(nameof(credential));
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            Tenant = tenant ?? throw new ArgumentNullException(nameof(tenant));
            Account = account;
        }
    }
}
