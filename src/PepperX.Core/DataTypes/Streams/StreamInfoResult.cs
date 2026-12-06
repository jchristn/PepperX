namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The fields of <c>XINFO STREAM</c>, in Redis 8.12's reply order. PepperX does not implement idempotent
    /// production (IDMP), so its fields report Redis's defaults.
    /// </summary>
    public sealed class StreamInfoResult
    {
        #region Public-Members

        /// <summary>
        /// <c>length</c>.
        /// </summary>
        public long Length { get; set; }

        /// <summary>
        /// <c>radix-tree-keys</c> (emulated: engines report the node count they would use).
        /// </summary>
        public long RadixTreeKeys { get; set; }

        /// <summary>
        /// <c>radix-tree-nodes</c> (emulated).
        /// </summary>
        public long RadixTreeNodes { get; set; }

        /// <summary>
        /// <c>last-generated-id</c>.
        /// </summary>
        public StreamId LastGeneratedId { get; set; }

        /// <summary>
        /// <c>max-deleted-entry-id</c>.
        /// </summary>
        public StreamId MaxDeletedEntryId { get; set; }

        /// <summary>
        /// <c>entries-added</c>.
        /// </summary>
        public long EntriesAdded { get; set; }

        /// <summary>
        /// <c>recorded-first-entry-id</c>.
        /// </summary>
        public StreamId RecordedFirstEntryId { get; set; }

        /// <summary>
        /// <c>idmp-duration</c>.
        /// </summary>
        public long IdmpDuration { get; set; } = 100;

        /// <summary>
        /// <c>idmp-maxsize</c>.
        /// </summary>
        public long IdmpMaxSize { get; set; } = 100;

        /// <summary>
        /// <c>pids-tracked</c>.
        /// </summary>
        public long PidsTracked { get; set; }

        /// <summary>
        /// <c>iids-tracked</c>.
        /// </summary>
        public long IidsTracked { get; set; }

        /// <summary>
        /// <c>iids-added</c>.
        /// </summary>
        public long IidsAdded { get; set; }

        /// <summary>
        /// <c>iids-duplicates</c>.
        /// </summary>
        public long IidsDuplicates { get; set; }

        /// <summary>
        /// <c>groups</c> (summary form).
        /// </summary>
        public long GroupCount { get; set; }

        /// <summary>
        /// <c>first-entry</c> (summary form), or null.
        /// </summary>
        public StreamEntry? FirstEntry { get; set; }

        /// <summary>
        /// <c>last-entry</c> (summary form), or null.
        /// </summary>
        public StreamEntry? LastEntry { get; set; }

        /// <summary>
        /// <c>entries</c> (<c>FULL</c>).
        /// </summary>
        public List<StreamEntry> Entries { get; set; } = new List<StreamEntry>();

        /// <summary>
        /// <c>groups</c> (<c>FULL</c>).
        /// </summary>
        public List<StreamGroupFullInfo> Groups { get; set; } = new List<StreamGroupFullInfo>();

        #endregion
    }
}
