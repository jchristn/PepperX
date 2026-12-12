namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A value read for the object protocols. Strings are not enveloped: the caller reads their bytes through the
    /// string path.
    /// </summary>
    public sealed class ValueReadResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the key exists.
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// The value's type.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; }

        /// <summary>
        /// The paged envelope with <see cref="ValueEnvelope.Count"/> and <see cref="ValueEnvelope.Truncated"/>
        /// set, or null for a string or a missing key.
        /// </summary>
        public ValueEnvelope? Envelope { get; set; }

        /// <summary>
        /// <c>geo</c> or <c>hyperloglog</c> when known, otherwise null.
        /// </summary>
        public string? EncodingHint { get; set; }

        /// <summary>
        /// Change counter (<c>x-pepperx-version</c>).
        /// </summary>
        public long Version { get; set; }

        /// <summary>
        /// Extent id, or null when missing.
        /// </summary>
        public string? ExtentId { get; set; }

        /// <summary>
        /// Key expiry, or null for none.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; }

        /// <summary>
        /// Version ID of the value read (<c>null</c> for the null version), or null when not reported.
        /// </summary>
        public string? VersionId { get; set; }

        /// <summary>
        /// True when a version read (<see cref="IValueEngine.ValueReadVersionAsync"/>) named a delete marker, which has
        /// no value (<see cref="Exists"/> is false).
        /// </summary>
        public bool IsDeleteMarker { get; set; }

        #endregion
    }
}
