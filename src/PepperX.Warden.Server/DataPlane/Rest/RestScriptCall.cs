namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// A forwarded request that calls a script, kept until the node has reported what it refused inside the script.
    /// Immutable.
    /// </summary>
    public sealed class RestScriptCall
    {
        /// <summary>
        /// The caller and request, for audit records. Read only. Never null.
        /// </summary>
        public RequestContext Context { get; }

        /// <summary>
        /// Scope of the script command. Never null.
        /// </summary>
        public OperationScope Scope { get; }

        /// <summary>
        /// Whether the rules refuse any command, so that a missing report matters.
        /// </summary>
        public bool Refuses { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">The caller and request.</param>
        /// <param name="scope">Scope of the script command.</param>
        /// <param name="refuses">Whether the rules refuse any command.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="scope"/> is null.</exception>
        public RestScriptCall(RequestContext context, OperationScope scope, bool refuses)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Refuses = refuses;
        }
    }
}
