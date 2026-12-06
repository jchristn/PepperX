namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// A pending entry released with <c>XNACK</c> (Redis 8.12): still in the group's pending entries list, owned by
    /// no consumer. In the envelope it appears among the group's pending entries with an empty consumer name.
    /// </summary>
    public sealed class RdbStreamNackedEntry
    {
        #region Public-Members

        /// <summary>
        /// Group name bytes.
        /// </summary>
        public byte[] Group { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Entry id.
        /// </summary>
        public StreamId Id { get; set; } = StreamId.Min;

        #endregion
    }
}
