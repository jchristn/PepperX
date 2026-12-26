namespace PepperX.Warden.Core.Security
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// One NTLMv2 sign-in over SMB (FILE_PROTOCOLS_PLAN.md FP10.2), from looking up who the client says it is to the check of its
    /// proof, which the SMB server makes against <see cref="NtHash"/>. When the lookup refuses, there is no hash and
    /// <see cref="Refusal"/> says why, for the audit record only: the client is told the same as for a wrong password.
    /// </summary>
    public sealed class NtlmSignIn
    {
        /// <summary>
        /// The method the user name stands for.
        /// </summary>
        public SmbAuthMethodEnum Method { get; set; } = SmbAuthMethodEnum.AccessKey;

        /// <summary>
        /// The user name as presented: an access key or a user ID.
        /// </summary>
        public string UserName { get; set; } = String.Empty;

        /// <summary>
        /// The request context of the sign-in. Its principal is set by the lookup and holds only once the proof is checked.
        /// </summary>
        public RequestContext Context { get; }

        /// <summary>
        /// The NT hash to check the client's proof against, or null when the sign-in is refused. Never logged or stored.
        /// </summary>
        public byte[]? NtHash { get; set; } = null;

        /// <summary>
        /// Why the lookup refused, or null.
        /// </summary>
        public string? Refusal { get; set; } = null;

        /// <summary>
        /// The encrypted secret or SMB password the hash came from. When the stored value differs, the secret was changed and
        /// sessions that signed in with the old one end.
        /// </summary>
        internal string? SecretFingerprint { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public NtlmSignIn(RequestContext context)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
        }
    }
}
