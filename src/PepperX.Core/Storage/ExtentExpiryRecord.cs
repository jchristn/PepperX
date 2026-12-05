namespace PepperX.Core.Storage
{
    using System;

    /// <summary>
    /// A small sidecar stored next to an extent when its expiry is changed after it was written (EXPIRE,
    /// PERSIST, or the REST expiry route). Extents are immutable, so the expiry stamped in the extent header
    /// at write time cannot be rewritten; the sidecar records the current value so a database rebuilt from
    /// storage honours the change. When present, it overrides the header.
    /// </summary>
    public class ExtentExpiryRecord
    {
        #region Public-Members

        /// <summary>
        /// Extent identifier the record belongs to.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// The current absolute UTC expiry, or null when the expiry was cleared (the object never expires).
        /// </summary>
        public DateTime? ExpiresUtc
        {
            get
            {
                return _ExpiresUtc;
            }
            set
            {
                // JSON deserialization yields a local-kind value for a timestamp with an offset; comparisons
                // against DateTime.UtcNow ignore Kind, so normalize here or a live object can look expired.
                _ExpiresUtc = value.HasValue ? PepperX.Core.Models.ObjectExpiry.ToUtc(value.Value) : (DateTime?)null;
            }
        }

        /// <summary>
        /// UTC timestamp of the change.
        /// </summary>
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private DateTime? _ExpiresUtc = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty record.
        /// </summary>
        public ExtentExpiryRecord()
        {
        }

        #endregion
    }
}
