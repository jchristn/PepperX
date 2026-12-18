namespace PepperX.Warden.Server.DataPlane
{
    using System;

    /// <summary>
    /// The tenant has as many requests under way as it may have, so a handler gave its request up before it changed
    /// anything. <see cref="DataPlaneGate"/> answers 429.
    /// </summary>
    internal sealed class TenantShareException : Exception
    {
        /// <summary>
        /// The state of the request, for its history entry.
        /// </summary>
        internal object State { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">The state of the request, for its history entry.</param>
        internal TenantShareException(object state)
            : base("The tenant has as many requests under way as it may have at once.")
        {
            State = state;
        }
    }
}
