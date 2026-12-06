namespace PepperX.Core.Database.Postgresql
{
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A stream's counters (the <c>stream_meta</c> row): what <c>XINFO STREAM</c> reports beyond its entries.
    /// </summary>
    public sealed class StreamMeta
    {
        #region Public-Members

        /// <summary>
        /// The greatest id ever added (<c>last-generated-id</c>).
        /// </summary>
        public StreamId LastId { get; set; } = StreamId.Min;

        /// <summary>
        /// The greatest id ever deleted (<c>max-deleted-entry-id</c>).
        /// </summary>
        public StreamId MaxDeletedId { get; set; } = StreamId.Min;

        /// <summary>
        /// Number of entries ever added (<c>entries-added</c>).
        /// </summary>
        public long EntriesAdded { get; set; } = 0;

        #endregion
    }
}
