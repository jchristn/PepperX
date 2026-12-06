namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// One idempotent-producer record of a stream (<c>XADD IDMP</c>): the idempotency id and the entry it added.
    /// </summary>
    public sealed class RdbStreamIdmpEntry
    {
        #region Public-Members

        /// <summary>
        /// Idempotency id bytes.
        /// </summary>
        public byte[] Iid { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// The entry id it produced.
        /// </summary>
        public StreamId Id { get; set; } = StreamId.Min;

        #endregion
    }
}
