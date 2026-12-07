namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The <c>Analytics</c> block of the settings response, and the <c>Settings</c> field of the analytics catalog.
    /// </summary>
    public class AnalyticsSettings
    {
        #region Public-Members

        /// <summary>Whether requests are recorded.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Seconds between flushes of the recorder into rollups, 5 to 60.</summary>
        public int FlushIntervalSeconds { get; set; } = 15;

        /// <summary>Seconds between gauge samples, 10 to 3600.</summary>
        public int SampleIntervalSeconds { get; set; } = 60;

        /// <summary>Hours 1-minute buckets are kept, 1 to 168.</summary>
        public int MinuteRetentionHours { get; set; } = 26;

        /// <summary>Days 15-minute buckets are kept, 1 to 90.</summary>
        public int QuarterHourRetentionDays { get; set; } = 8;

        /// <summary>Days 60-minute buckets are kept, 1 to 400.</summary>
        public int HourRetentionDays { get; set; } = 35;

        /// <summary>Days 360-minute buckets are kept, 1 to 3650.</summary>
        public int SixHourRetentionDays { get; set; } = 90;

        /// <summary>Most bytes analytics may hold in Memory mode, 1 MiB to 4 GiB; never counted against MaxMemoryBytes.</summary>
        public long MemoryMaxBytes { get; set; } = 67108864;

        /// <summary>Most series recorded; further ones go to <c>(other)</c>.</summary>
        public int MaxSeries { get; set; } = 2000;

        /// <summary>Most containers tracked; further ones go to <c>(other)</c>.</summary>
        public int MaxContainers { get; set; } = 500;

        /// <summary>Recorder stripes; 0 picks automatically (applies at the next start).</summary>
        public int RecorderStripes { get; set; } = 0;

        /// <summary>REST path globs that are not recorded.</summary>
        public List<string> ExcludePaths
        {
            get
            {
                return _ExcludePaths;
            }
            set
            {
                _ExcludePaths = value ?? new List<string>();
            }
        }

        /// <summary>Requests at or over this total time are kept as slow requests.</summary>
        public int SlowRequestThresholdMs { get; set; } = 100;

        /// <summary>Most slow requests kept per minute; 0 disables.</summary>
        public int SlowRequestMaxPerMinute { get; set; } = 60;

        /// <summary>Days slow requests are kept.</summary>
        public int SlowRequestRetentionDays { get; set; } = 7;

        /// <summary>Whether keys are captured for top keys and slow requests.</summary>
        public bool CaptureKeys { get; set; } = true;

        /// <summary>One request in this many is sampled for top keys.</summary>
        public int KeySampleRate { get; set; } = 100;

        /// <summary>Keys tracked per container for top keys.</summary>
        public int TopKeysPerContainer { get; set; } = 32;

        /// <summary>Whether client names are captured.</summary>
        public bool CaptureClients { get; set; } = true;

        #endregion

        #region Private-Members

        private List<string> _ExcludePaths = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsSettings()
        {
        }

        #endregion
    }
}
