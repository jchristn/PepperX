namespace PepperX.Warden.Server.DataPlane.Rest
{
    using PepperX.Warden.Core.Models;
    using Switchboard.Core;

    /// <summary>
    /// A container a route names, resolved in the caller's tenant and authorized, or the refusal to send instead.
    /// Exactly one of <see cref="Container"/> and <see cref="Refusal"/> is set.
    /// </summary>
    public sealed class RestResolution
    {
        /// <summary>
        /// The container, or null when refused.
        /// </summary>
        public FrontendContainer? Container { get; set; } = null;

        /// <summary>
        /// The refusal (403, or 404 for a container the tenant does not have), or null.
        /// </summary>
        public GatewayDecision? Refusal { get; set; } = null;
    }
}
