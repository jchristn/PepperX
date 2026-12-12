namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A container's version retention settings (D4): how long noncurrent versions are kept, how many of the newest
    /// noncurrent versions of each key are always kept, and whether lone delete markers are cleaned up. The S3
    /// lifecycle subset (<c>NoncurrentVersionExpiration</c>, <c>Expiration</c> with <c>ExpiredObjectDeleteMarker</c>)
    /// and the REST, WebSockets, MCP, and dashboard settings edit these same values. Setters validate and throw;
    /// they do not clamp. Not thread-safe.
    /// </summary>
    public class ContainerRetentionSettings
    {
        #region Public-Members

        /// <summary>
        /// Smallest accepted <see cref="NoncurrentVersionExpirationDays"/>: 1.
        /// </summary>
        public const int MinNoncurrentVersionExpirationDays = 1;

        /// <summary>
        /// Largest accepted <see cref="NoncurrentVersionExpirationDays"/>: 36,500 (about a hundred years).
        /// </summary>
        public const int MaxNoncurrentVersionExpirationDays = 36500;

        /// <summary>
        /// Smallest accepted <see cref="NewerNoncurrentVersions"/>: 1.
        /// </summary>
        public const int MinNewerNoncurrentVersions = 1;

        /// <summary>
        /// Largest accepted <see cref="NewerNoncurrentVersions"/>: 100, as Amazon S3 allows.
        /// </summary>
        public const int MaxNewerNoncurrentVersions = 100;

        /// <summary>
        /// Days after a version becomes noncurrent before retention permanently deletes it (measured from when it
        /// became noncurrent, as Amazon S3 does). Null (the default) keeps noncurrent versions until they are deleted
        /// by version ID. Minimum 1, maximum 36,500.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 36,500.</exception>
        public int? NoncurrentVersionExpirationDays
        {
            get
            {
                return _NoncurrentVersionExpirationDays;
            }
            set
            {
                _NoncurrentVersionExpirationDays = ValidateNoncurrentDays(value, nameof(NoncurrentVersionExpirationDays));
            }
        }

        /// <summary>
        /// The number of newest noncurrent versions of each key that retention keeps regardless of age. Null (the
        /// default) applies no floor. Minimum 1, maximum 100.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 100.</exception>
        public int? NewerNoncurrentVersions
        {
            get
            {
                return _NewerNoncurrentVersions;
            }
            set
            {
                _NewerNoncurrentVersions = ValidateNewerNoncurrentVersions(value, nameof(NewerNoncurrentVersions));
            }
        }

        /// <summary>
        /// When true, a delete marker that is the only remaining version of its key is removed by the retention
        /// sweep. Default false.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// True when no retention rule is set: no expiry days, no newer-version floor, and no marker cleanup.
        /// </summary>
        public bool IsEmpty
        {
            get
            {
                return !_NoncurrentVersionExpirationDays.HasValue && !_NewerNoncurrentVersions.HasValue && !ExpiredObjectDeleteMarkerCleanup;
            }
        }

        #endregion

        #region Private-Members

        private int? _NoncurrentVersionExpirationDays = null;
        private int? _NewerNoncurrentVersions = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty retention settings (no rule set).
        /// </summary>
        public ContainerRetentionSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate a noncurrent expiry in days: null, or 1 to 36,500.
        /// </summary>
        /// <param name="value">Candidate value.</param>
        /// <param name="paramName">Name reported by the exception.</param>
        /// <returns>The value unchanged.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 36,500.</exception>
        public static int? ValidateNoncurrentDays(int? value, string paramName)
        {
            if (value.HasValue && (value.Value < MinNoncurrentVersionExpirationDays || value.Value > MaxNoncurrentVersionExpirationDays))
            {
                throw new ArgumentOutOfRangeException(paramName, value.Value, "Must be between " + MinNoncurrentVersionExpirationDays + " and " + MaxNoncurrentVersionExpirationDays + " days, or null.");
            }
            return value;
        }

        /// <summary>
        /// Validate a newer-noncurrent-versions floor: null, or 1 to 100.
        /// </summary>
        /// <param name="value">Candidate value.</param>
        /// <param name="paramName">Name reported by the exception.</param>
        /// <returns>The value unchanged.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 100.</exception>
        public static int? ValidateNewerNoncurrentVersions(int? value, string paramName)
        {
            if (value.HasValue && (value.Value < MinNewerNoncurrentVersions || value.Value > MaxNewerNoncurrentVersions))
            {
                throw new ArgumentOutOfRangeException(paramName, value.Value, "Must be between " + MinNewerNoncurrentVersions + " and " + MaxNewerNoncurrentVersions + ", or null.");
            }
            return value;
        }

        /// <summary>
        /// Create a copy.
        /// </summary>
        /// <returns>A copy carrying the same values.</returns>
        public ContainerRetentionSettings Clone()
        {
            return new ContainerRetentionSettings
            {
                NoncurrentVersionExpirationDays = NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = ExpiredObjectDeleteMarkerCleanup
            };
        }

        #endregion
    }
}
