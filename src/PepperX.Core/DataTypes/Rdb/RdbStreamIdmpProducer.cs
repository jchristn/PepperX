namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One idempotent producer of a stream and its records, oldest first.
    /// </summary>
    public sealed class RdbStreamIdmpProducer
    {
        #region Public-Members

        /// <summary>
        /// Producer id bytes.
        /// </summary>
        public byte[] ProducerId { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Records, in insertion order.
        /// </summary>
        public List<RdbStreamIdmpEntry> Entries { get; set; } = new List<RdbStreamIdmpEntry>();

        #endregion
    }
}
