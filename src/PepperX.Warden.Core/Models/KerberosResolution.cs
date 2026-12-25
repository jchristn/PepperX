namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// Who a Kerberos principal is in Warden: the realm's tenant and the user it maps to, or why it maps to no one.
    /// </summary>
    public class KerberosResolution
    {
        /// <summary>
        /// Realm record, or null when the realm is not registered.
        /// </summary>
        public KerberosRealm? Realm { get; set; } = null;

        /// <summary>
        /// The user, or null when the principal maps to none.
        /// </summary>
        public User? User { get; set; } = null;

        /// <summary>
        /// Why the principal maps to no one, or null when it maps to a user. Safe for audit records.
        /// </summary>
        public string? Refusal { get; set; } = null;

        /// <summary>
        /// Whether the principal maps to an active user.
        /// </summary>
        public bool Mapped
        {
            get
            {
                return User != null && Refusal == null;
            }
        }

        /// <summary>
        /// A refusal.
        /// </summary>
        /// <param name="realm">Realm record, or null.</param>
        /// <param name="reason">Reason.</param>
        /// <returns>The resolution.</returns>
        public static KerberosResolution Refuse(KerberosRealm? realm, string reason)
        {
            return new KerberosResolution { Realm = realm, Refusal = reason ?? String.Empty };
        }
    }
}
