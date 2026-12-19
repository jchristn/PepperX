namespace PepperX.StorageNode.Core.Settings
{
    using System;

    /// <summary>
    /// Keys that requests to a storage node are signed with.
    /// </summary>
    public class StorageNodeAuthSettings
    {
        /// <summary>
        /// Key that every controller signs with: 32 to 512 printable ASCII characters without spaces.
        /// </summary>
        public string ClusterKey { get; set; } = String.Empty;

        /// <summary>
        /// Key that is accepted too while the key is rotated. Null otherwise.
        /// </summary>
        public string? PreviousClusterKey { get; set; } = null;

        /// <summary>
        /// Largest difference between the clocks of a controller and this storage node, in seconds. 30 to 3600; default 300.
        /// </summary>
        public int ClockSkewSeconds
        {
            get
            {
                return _ClockSkewSeconds;
            }
            set
            {
                _ClockSkewSeconds = Math.Clamp(value, 30, 3600);
            }
        }

        private int _ClockSkewSeconds = 300;
    }
}
