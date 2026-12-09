namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;

    /// <summary>
    /// A container a RESP connection selected, as resolved by <see cref="IRespContainerResolver"/>. Immutable and
    /// thread-safe.
    /// </summary>
    public sealed class RespContainerTarget
    {
        /// <summary>
        /// The frontend name the tenant sees (in <c>CLIENT INFO</c> and <c>CLIENT LIST</c>). Never null or empty.
        /// </summary>
        public string FrontendName { get; }

        /// <summary>
        /// The backend container name on the node, sent as <c>PEPPERX.SELECT &lt;backend&gt;</c>. Never shown to a
        /// tenant. Never null or empty.
        /// </summary>
        public string BackendName { get; }

        /// <summary>
        /// The frontend container's ID (<c>wct_</c>), the resource ID for container-scoped grants, or null when the
        /// container does not exist yet (created on first write, W7.5); authorization is then tenant-level.
        /// </summary>
        public string? ResourceId { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="frontendName">Frontend name.</param>
        /// <param name="backendName">Backend name.</param>
        /// <param name="resourceId">Frontend container ID, or null.</param>
        /// <exception cref="ArgumentException">A name is null or empty.</exception>
        public RespContainerTarget(string frontendName, string backendName, string? resourceId)
        {
            ArgumentException.ThrowIfNullOrEmpty(frontendName);
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            FrontendName = frontendName;
            BackendName = backendName;
            ResourceId = String.IsNullOrEmpty(resourceId) ? null : resourceId;
        }
    }
}
