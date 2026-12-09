namespace PepperX.Warden.Core.Services
{
    /// <summary>
    /// What a data-plane decision (Switchboard's <c>GatewayDecision.State</c>) or a TCP session handler
    /// (<c>TcpSessionContext.State</c>) carries for request history (W6.4). Switchboard hands the state back unchanged
    /// in its completion summaries, which carry no headers, bodies, or query strings, so these members are the only
    /// way an entry learns the tenant, the principal, and the frontend path. A data plane's own state type implements
    /// this interface, or uses <see cref="RequestHistoryState"/>.
    /// </summary>
    public interface IRequestHistoryState
    {
        /// <summary>
        /// Tenant ID, or null.
        /// </summary>
        string? TenantId { get; }

        /// <summary>
        /// User ID (the user, or a credential's owner), or null.
        /// </summary>
        string? UserId { get; }

        /// <summary>
        /// Principal display name, or null.
        /// </summary>
        string? PrincipalName { get; }

        /// <summary>
        /// The path the client sent (before Warden rewrote container names), or null to use the summary's path.
        /// </summary>
        string? FrontendPath { get; }

        /// <summary>
        /// Commands a TCP session carried; 0 for HTTP requests.
        /// </summary>
        long Commands { get; }

        /// <summary>
        /// Commands a TCP session had denied; 0 for HTTP requests.
        /// </summary>
        long Denials { get; }
    }
}
