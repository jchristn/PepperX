namespace PepperX.StorageNode.Core.Settings
{
    using System;

    /// <summary>
    /// How a storage node reads its shards in the background to find damage.
    /// </summary>
    public class StorageScrubSettings
    {
        /// <summary>
        /// Hours from the end of one scrub of a volume to the start of the next. 1 to 8760; default 168.
        /// </summary>
        public int IntervalHours
        {
            get
            {
                return _IntervalHours;
            }
            set
            {
                _IntervalHours = Math.Clamp(value, 1, 8760);
            }
        }

        /// <summary>
        /// Most bytes to read per second and volume. 1048576 to 10737418240; default 52428800.
        /// </summary>
        public long BytesPerSecond
        {
            get
            {
                return _BytesPerSecond;
            }
            set
            {
                _BytesPerSecond = Math.Clamp(value, 1048576, 10737418240);
            }
        }

        private int _IntervalHours = 168;
        private long _BytesPerSecond = 52428800;
    }
}
