namespace PepperX.Core.DataTypes.Rdb
{
    /// <summary>
    /// The result of <c>DUMP</c>: the payload, or null when the key does not exist.
    /// </summary>
    public sealed class DumpResult
    {
        #region Public-Members

        /// <summary>
        /// The <c>DUMP</c> payload (<see cref="RdbValueCodec.Encode"/>), or null for a missing key.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        #endregion
    }
}
