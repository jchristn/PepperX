namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// A request was denied by authorization (W5.9). Thrown by code paths that cannot return the denial directly; the
    /// host turns it into the failure body of <see cref="Responses.AuthorizationFailure"/>.
    /// </summary>
    public class AuthorizationDeniedException : Exception
    {
        /// <summary>
        /// The operation. Never null.
        /// </summary>
        public OperationScope Scope { get; }

        /// <summary>
        /// The denial. Never null.
        /// </summary>
        public AuthorizationDecision Decision { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="scope">Operation.</param>
        /// <param name="decision">Denial.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public AuthorizationDeniedException(OperationScope scope, AuthorizationDecision decision)
            : base("Not permitted: " + (decision ?? throw new ArgumentNullException(nameof(decision))).Reason)
        {
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Decision = decision;
        }
    }
}
