namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;

    /// <summary>
    /// RedisBloom's module configuration (<c>bf-error-rate</c>, <c>bf-initial-size</c>, <c>bf-expansion-factor</c>,
    /// <c>cf-bucket-size</c>, <c>cf-initial-size</c>, <c>cf-max-iterations</c>, <c>cf-expansion-factor</c>,
    /// <c>cf-max-expansions</c>) with Redis 8.12.1's defaults and ranges, plus PepperX's allocation ceiling. The
    /// parsers read <see cref="Default"/>; a server may change it at startup.
    /// </summary>
    public sealed class ProbabilisticSettings
    {
        #region Public-Members

        /// <summary>
        /// The settings the parsers and operations use.
        /// </summary>
        public static ProbabilisticSettings Default { get; set; } = new ProbabilisticSettings();

        /// <summary>
        /// Default Bloom error rate (<c>bf-error-rate</c>, default 0.01, exclusive range (0, 1); values above 0.25
        /// are treated as 0.25).
        /// </summary>
        public double BloomErrorRate
        {
            get
            {
                return _BloomErrorRate;
            }
            set
            {
                if (!(value > 0 && value < 1)) throw new ArgumentOutOfRangeException(nameof(BloomErrorRate));
                _BloomErrorRate = value > BloomErrorRateCap ? BloomErrorRateCap : value;
            }
        }

        /// <summary>
        /// Default Bloom capacity (<c>bf-initial-size</c>, default 100, range [1, 2^30]).
        /// </summary>
        public long BloomInitialSize
        {
            get
            {
                return _BloomInitialSize;
            }
            set
            {
                if (value < BloomInitialSizeMin || value > BloomInitialSizeMax) throw new ArgumentOutOfRangeException(nameof(BloomInitialSize));
                _BloomInitialSize = value;
            }
        }

        /// <summary>
        /// Default Bloom expansion (<c>bf-expansion-factor</c>, default 2, range [0, 32768]; 0 means non-scaling).
        /// </summary>
        public long BloomExpansion
        {
            get
            {
                return _BloomExpansion;
            }
            set
            {
                if (value < ExpansionMin || value > ExpansionMax) throw new ArgumentOutOfRangeException(nameof(BloomExpansion));
                _BloomExpansion = value;
            }
        }

        /// <summary>
        /// Default Cuckoo bucket size (<c>cf-bucket-size</c>, default 2, range [1, 255]).
        /// </summary>
        public long CuckooBucketSize
        {
            get
            {
                return _CuckooBucketSize;
            }
            set
            {
                if (value < 1 || value > CuckooBucketSizeMax) throw new ArgumentOutOfRangeException(nameof(CuckooBucketSize));
                _CuckooBucketSize = value;
            }
        }

        /// <summary>
        /// Default Cuckoo capacity (<c>cf-initial-size</c>, default 1024, range [2 * bucket size, 2^30]).
        /// </summary>
        public long CuckooInitialSize
        {
            get
            {
                return _CuckooInitialSize;
            }
            set
            {
                if (value < CuckooInitialSizeMin || value > CuckooInitialSizeMax) throw new ArgumentOutOfRangeException(nameof(CuckooInitialSize));
                _CuckooInitialSize = value;
            }
        }

        /// <summary>
        /// Default Cuckoo maximum kick-out iterations (<c>cf-max-iterations</c>, default 20, range [1, 65535]).
        /// </summary>
        public long CuckooMaxIterations
        {
            get
            {
                return _CuckooMaxIterations;
            }
            set
            {
                if (value < 1 || value > CuckooMaxIterationsMax) throw new ArgumentOutOfRangeException(nameof(CuckooMaxIterations));
                _CuckooMaxIterations = value;
            }
        }

        /// <summary>
        /// Default Cuckoo expansion (<c>cf-expansion-factor</c>, default 1, range [0, 32768]).
        /// </summary>
        public long CuckooExpansion
        {
            get
            {
                return _CuckooExpansion;
            }
            set
            {
                if (value < ExpansionMin || value > ExpansionMax) throw new ArgumentOutOfRangeException(nameof(CuckooExpansion));
                _CuckooExpansion = value;
            }
        }

        /// <summary>
        /// Most sub-filters a Cuckoo filter may have before inserts fail with <c>Maximum expansions reached</c>
        /// (<c>cf-max-expansions</c>, default 32, range [1, 65536]).
        /// </summary>
        public long CuckooMaxExpansions
        {
            get
            {
                return _CuckooMaxExpansions;
            }
            set
            {
                if (value < 1 || value > CuckooMaxExpansionsMax) throw new ArgumentOutOfRangeException(nameof(CuckooMaxExpansions));
                _CuckooMaxExpansions = value;
            }
        }

        /// <summary>
        /// Largest sketch image PepperX allocates in one structure; a larger request fails as Redis fails an
        /// allocation (<c>ERR Insufficient memory to create filter</c> and the per-type equivalents). Default 4 GiB.
        /// </summary>
        public long MaxSketchBytes
        {
            get
            {
                return _MaxSketchBytes;
            }
            set
            {
                if (value < 1024) throw new ArgumentOutOfRangeException(nameof(MaxSketchBytes));
                _MaxSketchBytes = value;
            }
        }

        /// <summary>Error rates above this are treated as it (RedisBloom's <c>BF_ERROR_RATE_CAP</c>, 0.25).</summary>
        public static double BloomErrorRateCap => 0.25;

        /// <summary>Smallest Bloom capacity (1).</summary>
        public static long BloomInitialSizeMin => 1;

        /// <summary>Largest Bloom capacity (2^30).</summary>
        public static long BloomInitialSizeMax => 1L << 30;

        /// <summary>Smallest expansion (0).</summary>
        public static long ExpansionMin => 0;

        /// <summary>Largest expansion (32768).</summary>
        public static long ExpansionMax => 32768;

        /// <summary>Largest Cuckoo bucket size (255).</summary>
        public static long CuckooBucketSizeMax => 255;

        /// <summary>Smallest Cuckoo capacity accepted by <c>CF.INSERT CAPACITY</c> (4, twice the default bucket size).</summary>
        public long CuckooInitialSizeMin => _CuckooBucketSize * 2;

        /// <summary>Largest Cuckoo capacity (2^30).</summary>
        public static long CuckooInitialSizeMax => 1L << 30;

        /// <summary>Largest Cuckoo iteration count (65535).</summary>
        public static long CuckooMaxIterationsMax => 65535;

        /// <summary>Largest <c>cf-max-expansions</c> (65536).</summary>
        public static long CuckooMaxExpansionsMax => 65536;

        #endregion

        #region Private-Members

        private double _BloomErrorRate = 0.01;
        private long _BloomInitialSize = 100;
        private long _BloomExpansion = 2;
        private long _CuckooBucketSize = 2;
        private long _CuckooInitialSize = 1024;
        private long _CuckooMaxIterations = 20;
        private long _CuckooExpansion = 1;
        private long _CuckooMaxExpansions = 32;
        private long _MaxSketchBytes = 4L * 1024 * 1024 * 1024;

        #endregion
    }
}
