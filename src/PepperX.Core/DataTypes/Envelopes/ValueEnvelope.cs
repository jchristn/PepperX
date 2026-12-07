namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A structured value in its protocol-neutral form: what the JSON envelope carries on REST, S3,
    /// WebSockets, and MCP, and what the engines produce for a read and accept for a write. Strings have no
    /// envelope; they travel as their bytes.
    /// </summary>
    public abstract class ValueEnvelope
    {
        #region Public-Members

        /// <summary>
        /// Content type of a JSON envelope. Any other content type on a write stores a string.
        /// </summary>
        public const string ContentType = "application/vnd.pepperx.value+json";

        /// <summary>
        /// The value's type.
        /// </summary>
        public abstract ValueTypeEnum ValueType { get; }

        /// <summary>
        /// Total members in the value, whether or not all are present (paging or truncation). Ignored on write.
        /// </summary>
        public long Count
        {
            get
            {
                return _Count;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(Count));
                _Count = value;
            }
        }

        /// <summary>
        /// Whether members were left out because the value has more than the render limit. Ignored on write.
        /// </summary>
        public bool Truncated { get; set; } = false;

        #endregion

        #region Private-Members

        private long _Count = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Number of members present in this envelope.
        /// </summary>
        /// <returns>Members present.</returns>
        public abstract long PresentCount();

        #endregion
    }
}
