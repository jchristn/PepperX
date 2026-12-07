namespace PepperX.Core.DataTypes.Envelopes
{
    using System;

    /// <summary>
    /// One hash field, its value, and its optional field expiry.
    /// </summary>
    public sealed class HashFieldEntry
    {
        #region Public-Members

        /// <summary>
        /// Field name bytes.
        /// </summary>
        public byte[] Field { get; }

        /// <summary>
        /// Value bytes.
        /// </summary>
        public byte[] Value { get; }

        /// <summary>
        /// Absolute UTC expiry of this field (<c>HEXPIRE</c>), or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a field entry.
        /// </summary>
        /// <param name="field">Field name bytes.</param>
        /// <param name="value">Value bytes.</param>
        /// <param name="expiresUtc">Field expiry, or null.</param>
        public HashFieldEntry(byte[] field, byte[] value, DateTime? expiresUtc = null)
        {
            Field = field ?? throw new ArgumentNullException(nameof(field));
            Value = value ?? throw new ArgumentNullException(nameof(value));
            ExpiresUtc = expiresUtc.HasValue ? DateTime.SpecifyKind(expiresUtc.Value.ToUniversalTime(), DateTimeKind.Utc) : (DateTime?)null;
        }

        #endregion
    }
}
