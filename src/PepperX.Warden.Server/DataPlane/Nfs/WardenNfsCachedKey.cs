namespace PepperX.Warden.Server.DataPlane.Nfs
{
    /// <summary>
    /// Which container of a tenant a key stands for, and when that was looked up.
    /// </summary>
    internal sealed class WardenNfsCachedKey
    {
        /// <summary>
        /// Container ID, or null when the tenant has none with the key.
        /// </summary>
        internal string? ContainerId { get; }

        /// <summary>
        /// When it was looked up (<see cref="System.Environment.TickCount64"/>).
        /// </summary>
        internal long ReadMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container ID, or null.</param>
        /// <param name="readMs">When it was looked up.</param>
        internal WardenNfsCachedKey(string? containerId, long readMs)
        {
            ContainerId = containerId;
            ReadMs = readMs;
        }
    }
}
