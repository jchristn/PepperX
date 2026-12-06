namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// A stream consumer's times as the RDB value keeps them (<c>XINFO STREAM FULL</c> reports them as
    /// <c>seen-time</c> and <c>active-time</c>). The envelope carries consumer names only.
    /// </summary>
    public sealed class RdbStreamConsumer
    {
        #region Public-Members

        /// <summary>
        /// Group name bytes.
        /// </summary>
        public byte[] Group { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Consumer name bytes.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Last time the consumer was seen (any read or claim attempt), Unix milliseconds.
        /// </summary>
        public long SeenUnixMs { get; set; } = 0;

        /// <summary>
        /// Last successful read or claim, Unix milliseconds; -1 when never active.
        /// </summary>
        public long ActiveUnixMs { get; set; } = -1;

        #endregion
    }
}
