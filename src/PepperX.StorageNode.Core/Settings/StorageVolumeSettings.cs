namespace PepperX.StorageNode.Core.Settings
{
    using System;

    /// <summary>
    /// One volume of a storage node.
    /// </summary>
    public class StorageVolumeSettings
    {
        /// <summary>
        /// Directory of the volume. Usually the mount point of one disk.
        /// </summary>
        public string Path { get; set; } = "./data/storage";

        /// <summary>
        /// Bytes of the file system that shards never take. 0 to 1099511627776; default 1073741824.
        /// </summary>
        public long ReservedBytes
        {
            get
            {
                return _ReservedBytes;
            }
            set
            {
                _ReservedBytes = Math.Clamp(value, 0, 1099511627776);
            }
        }

        /// <summary>
        /// Whether an empty path may take the place of a volume that is gone. Needed only then.
        /// </summary>
        public bool Initialize { get; set; } = false;

        private long _ReservedBytes = 1073741824;
    }
}
