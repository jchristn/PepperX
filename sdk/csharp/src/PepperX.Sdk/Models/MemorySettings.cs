namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The <c>Memory</c> block of the settings response: Memory-mode storage settings. Present in both modes; a Durable
    /// node reports the values it would use after a switch to Memory mode.
    /// </summary>
    public class MemorySettings
    {
        #region Public-Members

        /// <summary>Memory limit in bytes; 0 means 75% of available memory.</summary>
        public long MaxMemoryBytes { get; set; } = 0;

        /// <summary>Eviction policy, for example <c>noeviction</c> or <c>allkeys-lru</c>.</summary>
        public string EvictionPolicy { get; set; } = "noeviction";

        /// <summary>Keys sampled per eviction decision.</summary>
        public int EvictionSampleSize { get; set; } = 5;

        /// <summary>Largest single value in bytes.</summary>
        public long MaxObjectBytes { get; set; } = 0;

        /// <summary>Milliseconds between active expiry passes.</summary>
        public int ActiveExpiryIntervalMs { get; set; } = 100;

        /// <summary>Keys sampled per active expiry pass.</summary>
        public int ActiveExpirySampleSize { get; set; } = 20;

        /// <summary>Number of lock stripes (applies at the next start).</summary>
        public int LockStripes { get; set; } = 4096;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public MemorySettings()
        {
        }

        #endregion
    }
}
