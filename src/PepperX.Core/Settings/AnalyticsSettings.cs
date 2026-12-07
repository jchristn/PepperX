namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;

    /// <summary>
    /// Analytics configuration (block <c>Analytics</c> in <c>pepperx.json</c>): the per-request recorder, its
    /// rollup tiers and retention, the gauge sampler, slow requests, and top keys. Numeric fields are clamped on
    /// assignment.
    /// </summary>
    public class AnalyticsSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether requests are recorded. Default true. When false, recording costs one volatile read and query
        /// routes still answer from what is stored. Applied live.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Seconds between drains of the recorder into the open rollup buckets. Clamped to the range 5 to 60.
        /// Default 15. Applied live.
        /// </summary>
        public int FlushIntervalSeconds
        {
            get
            {
                return _FlushIntervalSeconds;
            }
            set
            {
                _FlushIntervalSeconds = Math.Clamp(value, 5, 60);
            }
        }

        /// <summary>
        /// Seconds between gauge samples. Clamped to the range 10 to 3,600. Default 60. Applied live.
        /// </summary>
        public int SampleIntervalSeconds
        {
            get
            {
                return _SampleIntervalSeconds;
            }
            set
            {
                _SampleIntervalSeconds = Math.Clamp(value, 10, 3600);
            }
        }

        /// <summary>
        /// Hours the 1-minute tier is kept. Clamped to the range 1 to 168. Default 26. Applied at the next prune.
        /// </summary>
        public int MinuteRetentionHours
        {
            get
            {
                return _MinuteRetentionHours;
            }
            set
            {
                _MinuteRetentionHours = Math.Clamp(value, 1, 168);
            }
        }

        /// <summary>
        /// Days the 15-minute tier is kept. Clamped to the range 1 to 90. Default 8. Applied at the next prune.
        /// </summary>
        public int QuarterHourRetentionDays
        {
            get
            {
                return _QuarterHourRetentionDays;
            }
            set
            {
                _QuarterHourRetentionDays = Math.Clamp(value, 1, 90);
            }
        }

        /// <summary>
        /// Days the 60-minute tier is kept. Clamped to the range 1 to 400. Default 35. Applied at the next prune.
        /// </summary>
        public int HourRetentionDays
        {
            get
            {
                return _HourRetentionDays;
            }
            set
            {
                _HourRetentionDays = Math.Clamp(value, 1, 400);
            }
        }

        /// <summary>
        /// Days the 360-minute tier is kept. Clamped to the range 1 to 3,650. Default 90. Applied at the next
        /// prune.
        /// </summary>
        public int SixHourRetentionDays
        {
            get
            {
                return _SixHourRetentionDays;
            }
            set
            {
                _SixHourRetentionDays = Math.Clamp(value, 1, 3650);
            }
        }

        /// <summary>
        /// Memory mode: most bytes the in-process analytics store may hold, reported separately and never counted
        /// against the memory limit. Clamped to the range 1 MiB to 4 GiB. Default 64 MiB. Applied live.
        /// </summary>
        public long MemoryMaxBytes
        {
            get
            {
                return _MemoryMaxBytes;
            }
            set
            {
                _MemoryMaxBytes = Math.Clamp(value, 1048576L, 4294967296L);
            }
        }

        /// <summary>
        /// Most series (protocol and operation pairs) the recorder tracks; later series are recorded as
        /// <c>(other)</c>. Clamped to the range 100 to 100,000. Default 2,000. Applies to new series only.
        /// </summary>
        public int MaxSeries
        {
            get
            {
                return _MaxSeries;
            }
            set
            {
                _MaxSeries = Math.Clamp(value, 100, 100000);
            }
        }

        /// <summary>
        /// Most container accumulators the recorder tracks; later containers are recorded as <c>(other)</c>.
        /// Clamped to the range 10 to 100,000. Default 500. Applies to new containers only.
        /// </summary>
        public int MaxContainers
        {
            get
            {
                return _MaxContainers;
            }
            set
            {
                _MaxContainers = Math.Clamp(value, 10, 100000);
            }
        }

        /// <summary>
        /// Total time in milliseconds at or above which a request is captured as slow. Clamped to the range 1 to
        /// 600,000. Default 100. Applied live.
        /// </summary>
        public int SlowRequestThresholdMs
        {
            get
            {
                return _SlowRequestThresholdMs;
            }
            set
            {
                _SlowRequestThresholdMs = Math.Clamp(value, 1, 600000);
            }
        }

        /// <summary>
        /// Most slow requests captured per minute; 0 disables capture. Clamped to the range 0 to 10,000. Default
        /// 60. Applied live.
        /// </summary>
        public int SlowRequestMaxPerMinute
        {
            get
            {
                return _SlowRequestMaxPerMinute;
            }
            set
            {
                _SlowRequestMaxPerMinute = Math.Clamp(value, 0, 10000);
            }
        }

        /// <summary>
        /// Days slow requests are kept (Memory mode also keeps at most 1,000 entries). Clamped to the range 1 to
        /// 90. Default 7. Applied live.
        /// </summary>
        public int SlowRequestRetentionDays
        {
            get
            {
                return _SlowRequestRetentionDays;
            }
            set
            {
                _SlowRequestRetentionDays = Math.Clamp(value, 1, 90);
            }
        }

        /// <summary>
        /// One request in this many is sampled for top keys. Clamped to the range 1 to 1,000,000. Default 100.
        /// Applied live.
        /// </summary>
        public int KeySampleRate
        {
            get
            {
                return _KeySampleRate;
            }
            set
            {
                _KeySampleRate = Math.Clamp(value, 1, 1000000);
            }
        }

        /// <summary>
        /// Keys tracked per container by the top-keys sketch. Clamped to the range 8 to 1,024. Default 32. Applied
        /// live.
        /// </summary>
        public int TopKeysPerContainer
        {
            get
            {
                return _TopKeysPerContainer;
            }
            set
            {
                _TopKeysPerContainer = Math.Clamp(value, 8, 1024);
            }
        }

        /// <summary>
        /// Recorder stripes per series and status class. 0 (the default) means automatic:
        /// <c>min(8, ProcessorCount)</c> rounded up to a power of two. Other values are clamped to the range 1 to 64
        /// and rounded up to a power of two. Applied at restart.
        /// </summary>
        public int RecorderStripes
        {
            get
            {
                return _RecorderStripes;
            }
            set
            {
                if (value <= 0)
                {
                    _RecorderStripes = 0;
                    return;
                }
                _RecorderStripes = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(value, 1, 64));
            }
        }

        /// <summary>
        /// Glob-style path patterns, as <c>RequestHistory.ExcludeBodyPaths</c>, whose requests are not recorded.
        /// Default <c>/v1.0/admin/analytics*</c>, so watching the Analytics page does not change what it shows.
        /// Never null. Applied live.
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
        /// Whether keys are captured for top keys and slow requests. Default true. Keys are user data; false
        /// removes them from every analytics output and stops storing them. Applied live.
        /// </summary>
        public bool CaptureKeys { get; set; } = true;

        /// <summary>
        /// Whether client names (RESP <c>lib-name</c>, the HTTP <c>User-Agent</c> product token, the MCP client
        /// name) are counted. Default true. Applied live.
        /// </summary>
        public bool CaptureClients { get; set; } = true;

        #endregion

        #region Private-Members

        private int _FlushIntervalSeconds = 15;
        private int _SampleIntervalSeconds = 60;
        private int _MinuteRetentionHours = 26;
        private int _QuarterHourRetentionDays = 8;
        private int _HourRetentionDays = 35;
        private int _SixHourRetentionDays = 90;
        private long _MemoryMaxBytes = 67108864L;
        private int _MaxSeries = 2000;
        private int _MaxContainers = 500;
        private int _SlowRequestThresholdMs = 100;
        private int _SlowRequestMaxPerMinute = 60;
        private int _SlowRequestRetentionDays = 7;
        private int _KeySampleRate = 100;
        private int _TopKeysPerContainer = 32;
        private int _RecorderStripes = 0;
        private List<string> _ExcludePaths = new List<string> { "/v1.0/admin/analytics*" };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate default analytics settings.
        /// </summary>
        public AnalyticsSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stripes the recorder uses: <see cref="RecorderStripes"/> when set, otherwise <c>min(8, ProcessorCount)</c>
        /// rounded up to a power of two.
        /// </summary>
        /// <returns>A power of two from 1 to 64.</returns>
        public int ResolveRecorderStripes()
        {
            if (_RecorderStripes > 0) return _RecorderStripes;
            int auto = Math.Clamp(Math.Min(8, Environment.ProcessorCount), 1, 64);
            return (int)BitOperations.RoundUpToPowerOf2((uint)auto);
        }

        /// <summary>
        /// Validate the section. Numeric fields are clamped on assignment, so this reports only what clamping
        /// cannot fix: an empty or whitespace exclude pattern.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            for (int i = 0; i < _ExcludePaths.Count; i++)
            {
                if (String.IsNullOrWhiteSpace(_ExcludePaths[i]))
                {
                    error = "Analytics.ExcludePaths[" + i + "] is empty.";
                    return false;
                }
            }
            error = null;
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public AnalyticsSettings Clone()
        {
            return new AnalyticsSettings
            {
                Enabled = Enabled,
                FlushIntervalSeconds = _FlushIntervalSeconds,
                SampleIntervalSeconds = _SampleIntervalSeconds,
                MinuteRetentionHours = _MinuteRetentionHours,
                QuarterHourRetentionDays = _QuarterHourRetentionDays,
                HourRetentionDays = _HourRetentionDays,
                SixHourRetentionDays = _SixHourRetentionDays,
                MemoryMaxBytes = _MemoryMaxBytes,
                MaxSeries = _MaxSeries,
                MaxContainers = _MaxContainers,
                SlowRequestThresholdMs = _SlowRequestThresholdMs,
                SlowRequestMaxPerMinute = _SlowRequestMaxPerMinute,
                SlowRequestRetentionDays = _SlowRequestRetentionDays,
                KeySampleRate = _KeySampleRate,
                TopKeysPerContainer = _TopKeysPerContainer,
                RecorderStripes = _RecorderStripes,
                ExcludePaths = new List<string>(_ExcludePaths),
                CaptureKeys = CaptureKeys,
                CaptureClients = CaptureClients
            };
        }

        #endregion
    }
}
