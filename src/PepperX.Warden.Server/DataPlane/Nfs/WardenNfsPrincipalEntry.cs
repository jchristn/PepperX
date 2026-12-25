namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;

    /// <summary>
    /// A cached authentication of an NFS identity: the principal, or why it is refused, until it expires.
    /// </summary>
    public sealed class WardenNfsPrincipalEntry
    {
        /// <summary>
        /// The principal, or null when refused.
        /// </summary>
        public WardenNfsPrincipal? Principal { get; }

        /// <summary>
        /// Why the identity is refused, or null.
        /// </summary>
        public string? Refusal { get; }

        /// <summary>
        /// When the entry expires, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long ExpiresMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="principal">Principal, or null.</param>
        /// <param name="refusal">Refusal, or null.</param>
        /// <param name="expiresMs">Expiry.</param>
        public WardenNfsPrincipalEntry(WardenNfsPrincipal? principal, string? refusal, long expiresMs)
        {
            Principal = principal;
            Refusal = refusal;
            ExpiresMs = expiresMs;
        }
    }
}
