namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// One SMB sign-in: who it is, and what it was last found to be allowed. The principal and its permissions are checked again
    /// after any authorization change and every <see cref="WardenSmbConnection.CheckTtl"/>.
    /// </summary>
    internal sealed class WardenSmbSession
    {
        /// <summary>
        /// Names the sign-in in OpenCIFS (the principal of its credential). Random; clients never see it.
        /// </summary>
        public string Key { get; } = Guid.NewGuid().ToString("N");

        /// <summary>
        /// The sign-in.
        /// </summary>
        public NtlmSignIn SignIn { get; }

        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// The principal as last read.
        /// </summary>
        public AuthenticationContext Authentication { get; set; }

        /// <summary>
        /// The tenant's encryption policy as last read.
        /// </summary>
        public SmbEncryptionEnum Encryption { get; set; }

        /// <summary>
        /// Whether the client proved its secret.
        /// </summary>
        public bool Completed { get; set; } = false;

        /// <summary>
        /// Why the session may not act any more, or null.
        /// </summary>
        public string? Ended { get; set; } = null;

        /// <summary>
        /// The authorization epoch of <see cref="CheckedMs"/>.
        /// </summary>
        public int CheckedEpoch { get; set; }

        /// <summary>
        /// When the principal was last checked, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long CheckedMs { get; set; }

        /// <summary>
        /// Operations found permitted, with the time each answer lapses.
        /// </summary>
        public ConcurrentDictionary<string, long> Permits { get; } = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Lets one call check the principal while others wait.
        /// </summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Who, for logs.
        /// </summary>
        public string Display
        {
            get
            {
                return (Authentication.PrincipalType == PrincipalTypeEnum.Credential ? "credential " : "user ") + (Authentication.PrincipalId ?? "unknown");
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="signIn">Sign-in whose lookup succeeded.</param>
        /// <param name="settings">The tenant's SMB settings in force.</param>
        /// <param name="epoch">Authorization epoch read before the lookup.</param>
        public WardenSmbSession(NtlmSignIn signIn, SmbTenantSettings settings, int epoch)
        {
            SignIn = signIn ?? throw new ArgumentNullException(nameof(signIn));
            ArgumentNullException.ThrowIfNull(settings);
            TenantId = signIn.Context.TenantId ?? throw new ArgumentException("The sign-in has no tenant.", nameof(signIn));
            Authentication = signIn.Context.Authentication;
            Encryption = settings.Encryption;
            CheckedEpoch = epoch;
            CheckedMs = Environment.TickCount64;
        }
    }
}
