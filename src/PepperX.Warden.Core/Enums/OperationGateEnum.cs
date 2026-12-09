namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How an operation is gated (W5.6). Every mapped operation names one gate; an unmapped operation is denied
    /// (D6).
    /// </summary>
    public enum OperationGateEnum
    {
        /// <summary>
        /// No authentication: health, readiness, OpenAPI, and token issuance (which authenticates itself).
        /// </summary>
        Anonymous,

        /// <summary>
        /// Any authenticated principal, without an RBAC check: connection housekeeping such as <c>PING</c>,
        /// MCP <c>initialize</c>, token refresh, and <c>whoami</c>.
        /// </summary>
        Authenticated,

        /// <summary>
        /// The bypass rules, then RBAC on the operation's resource type and operation.
        /// </summary>
        Authorized,

        /// <summary>
        /// System administrators only (an administrator principal or a user with <c>IsAdmin</c>). Tenant RBAC never
        /// permits these, whatever a role grants (node administration, Warden settings, proxy control, accounts,
        /// tenants, and system administrators; Q9).
        /// </summary>
        SystemOnly
    }
}
