namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Settings;

    /// <summary>
    /// The <c>Analytics</c> block of <c>GET /v1.0/admin/settings</c> and the analytics catalog (M25.8): every
    /// analytics setting under its settings-file name.
    /// </summary>
    public class AnalyticsSettingsView
    {
        #region Public-Members

        /// <summary>
        /// <c>Analytics.Enabled</c>. Live.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// <c>Analytics.FlushIntervalSeconds</c>, 5 to 60. Live.
        /// </summary>
        public int FlushIntervalSeconds { get; set; } = 15;

        /// <summary>
        /// <c>Analytics.SampleIntervalSeconds</c>, 10 to 3,600. Live.
        /// </summary>
        public int SampleIntervalSeconds { get; set; } = 60;

        /// <summary>
        /// <c>Analytics.MinuteRetentionHours</c>, 1 to 168. Live (next prune).
        /// </summary>
        public int MinuteRetentionHours { get; set; } = 26;

        /// <summary>
        /// <c>Analytics.QuarterHourRetentionDays</c>, 1 to 90. Live (next prune).
        /// </summary>
        public int QuarterHourRetentionDays { get; set; } = 8;

        /// <summary>
        /// <c>Analytics.HourRetentionDays</c>, 1 to 400. Live (next prune).
        /// </summary>
        public int HourRetentionDays { get; set; } = 35;

        /// <summary>
        /// <c>Analytics.SixHourRetentionDays</c>, 1 to 3,650. Live (next prune).
        /// </summary>
        public int SixHourRetentionDays { get; set; } = 90;

        /// <summary>
        /// <c>Analytics.MemoryMaxBytes</c>, 1 MiB to 4 GiB; Memory mode only. Live.
        /// </summary>
        public long MemoryMaxBytes { get; set; } = 67108864L;

        /// <summary>
        /// <c>Analytics.MaxSeries</c>, 100 to 100,000. Live for new series.
        /// </summary>
        public int MaxSeries { get; set; } = 2000;

        /// <summary>
        /// <c>Analytics.MaxContainers</c>, 10 to 100,000. Live for new containers.
        /// </summary>
        public int MaxContainers { get; set; } = 500;

        /// <summary>
        /// <c>Analytics.RecorderStripes</c>: 0 (automatic) or a power of two from 1 to 64. Needs a restart.
        /// </summary>
        public int RecorderStripes { get; set; } = 0;

        /// <summary>
        /// <c>Analytics.ExcludePaths</c>: path globs that are not recorded. Live.
        /// </summary>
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

        /// <summary>
        /// <c>Analytics.SlowRequestThresholdMs</c>, 1 to 600,000. Live.
        /// </summary>
        public int SlowRequestThresholdMs { get; set; } = 100;

        /// <summary>
        /// <c>Analytics.SlowRequestMaxPerMinute</c>, 0 (off) to 10,000. Live.
        /// </summary>
        public int SlowRequestMaxPerMinute { get; set; } = 60;

        /// <summary>
        /// <c>Analytics.SlowRequestRetentionDays</c>, 1 to 90. Live.
        /// </summary>
        public int SlowRequestRetentionDays { get; set; } = 7;

        /// <summary>
        /// <c>Analytics.CaptureKeys</c>. Live.
        /// </summary>
        public bool CaptureKeys { get; set; } = true;

        /// <summary>
        /// <c>Analytics.KeySampleRate</c>: one request in this many is sampled for top keys, 1 to 1,000,000. Live.
        /// </summary>
        public int KeySampleRate { get; set; } = 100;

        /// <summary>
        /// <c>Analytics.TopKeysPerContainer</c>, 8 to 1,024. Live.
        /// </summary>
        public int TopKeysPerContainer { get; set; } = 32;

        /// <summary>
        /// <c>Analytics.CaptureClients</c>. Live.
        /// </summary>
        public bool CaptureClients { get; set; } = true;

        #endregion

        #region Private-Members

        private List<string> _ExcludePaths = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSettingsView()
        {
        }

        /// <summary>
        /// Build from analytics settings.
        /// </summary>
        /// <param name="settings">Analytics settings.</param>
        /// <returns>View.</returns>
        public static AnalyticsSettingsView FromSettings(AnalyticsSettings settings)
        {
            if (settings == null) return new AnalyticsSettingsView();
            return new AnalyticsSettingsView
            {
                Enabled = settings.Enabled,
                FlushIntervalSeconds = settings.FlushIntervalSeconds,
                SampleIntervalSeconds = settings.SampleIntervalSeconds,
                MinuteRetentionHours = settings.MinuteRetentionHours,
                QuarterHourRetentionDays = settings.QuarterHourRetentionDays,
                HourRetentionDays = settings.HourRetentionDays,
                SixHourRetentionDays = settings.SixHourRetentionDays,
                MemoryMaxBytes = settings.MemoryMaxBytes,
                MaxSeries = settings.MaxSeries,
                MaxContainers = settings.MaxContainers,
                RecorderStripes = settings.RecorderStripes,
                ExcludePaths = new List<string>(settings.ExcludePaths),
                SlowRequestThresholdMs = settings.SlowRequestThresholdMs,
                SlowRequestMaxPerMinute = settings.SlowRequestMaxPerMinute,
                SlowRequestRetentionDays = settings.SlowRequestRetentionDays,
                CaptureKeys = settings.CaptureKeys,
                KeySampleRate = settings.KeySampleRate,
                TopKeysPerContainer = settings.TopKeysPerContainer,
                CaptureClients = settings.CaptureClients
            };
        }

        #endregion
    }
}
