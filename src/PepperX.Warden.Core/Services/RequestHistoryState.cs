namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// A plain <see cref="IRequestHistoryState"/>. The counters are updated with <see cref="Interlocked"/>, so a TCP
    /// session handler may count from several tasks.
    /// </summary>
    public class RequestHistoryState : IRequestHistoryState
    {
        /// <inheritdoc />
        public string? TenantId { get; set; } = null;

        /// <inheritdoc />
        public string? UserId { get; set; } = null;

        /// <inheritdoc />
        public string? PrincipalName { get; set; } = null;

        /// <inheritdoc />
        public string? FrontendPath { get; set; } = null;

        /// <inheritdoc />
        public long Commands
        {
            get
            {
                return Interlocked.Read(ref _Commands);
            }
        }

        /// <inheritdoc />
        public long Denials
        {
            get
            {
                return Interlocked.Read(ref _Denials);
            }
        }

        private long _Commands = 0;
        private long _Denials = 0;

        /// <summary>
        /// Build a state from an authenticated request context.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <param name="frontendPath">The path the client sent, or null.</param>
        /// <returns>The state. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static RequestHistoryState FromContext(RequestContext context, string? frontendPath)
        {
            ArgumentNullException.ThrowIfNull(context);
            RequestHistoryState state = new RequestHistoryState();
            state.TenantId = context.TenantId;
            state.UserId = context.UserId;
            state.PrincipalName = PrincipalNameOf(context);
            state.FrontendPath = frontendPath;
            return state;
        }

        /// <summary>
        /// The display name of a request's principal: the user's or administrator's email, or the credential's access
        /// key (an identifier, never the secret).
        /// </summary>
        /// <param name="context">Request context, or null.</param>
        /// <returns>The name, or null when unauthenticated.</returns>
        public static string? PrincipalNameOf(RequestContext? context)
        {
            if (context == null || !context.IsAuthenticated) return null;
            AuthenticationContext authn = context.Authentication;
            if (authn.PrincipalType == PrincipalTypeEnum.Credential && authn.Credential != null) return authn.Credential.AccessKey;
            if (authn.PrincipalType == PrincipalTypeEnum.Administrator && authn.Administrator != null) return authn.Administrator.Email;
            if (authn.User != null) return authn.User.Email;
            if (authn.Administrator != null) return authn.Administrator.Email;
            return null;
        }

        /// <summary>
        /// Count a command.
        /// </summary>
        /// <param name="denied">Whether it was denied.</param>
        public void CountCommand(bool denied)
        {
            Interlocked.Increment(ref _Commands);
            if (denied) Interlocked.Increment(ref _Denials);
        }
    }
}
