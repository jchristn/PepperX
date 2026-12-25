namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// An explicit mapping of one Kerberos principal of a tenant's realm to one of the tenant's users. It wins over the
    /// realm's mapping rule. Machine principals (<c>host/client.example</c>, <c>nfs/client.example</c>) that a client's
    /// rpc.gssd uses for its own state calls are mapped the same way.
    /// </summary>
    public class KerberosPrincipalMap
    {
        /// <summary>
        /// Identifier, a PrettyId with the <c>kpm_</c> prefix.
        /// </summary>
        public string Id { get; set; } = IdGenerator.KerberosPrincipalMapId();

        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Realm record.
        /// </summary>
        public string RealmId { get; set; } = String.Empty;

        /// <summary>
        /// The principal's name without the realm, such as <c>alice</c> or <c>host/client1.corp.example</c>. Compared exactly,
        /// as Kerberos does. Unique in the realm.
        /// </summary>
        public string Principal { get; set; } = String.Empty;

        /// <summary>
        /// User the principal acts as.
        /// </summary>
        public string UserId { get; set; } = String.Empty;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last change, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
