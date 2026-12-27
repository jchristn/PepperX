namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// The content a snapshot keeps in its records and not in files of its own: inline bytes, and the payloads its piece lists share
    /// with the files (FP19.2). It counts as staged bytes, since eviction cannot free it. Not safe for concurrent use; the snapshot's
    /// owner calls <see cref="Hold"/> and <see cref="Release"/> once each.
    /// </summary>
    internal sealed class MemorySnapshotContent
    {
        #region Internal-Members

        /// <summary>
        /// Bytes of inline content.
        /// </summary>
        internal long InlineBytes { get; private set; } = 0;

        /// <summary>
        /// The payloads the pieces read, each once.
        /// </summary>
        internal List<MemoryPayload> Payloads { get; } = new List<MemoryPayload>();

        #endregion

        #region Private-Members

        private readonly HashSet<MemoryPayload> _Seen = new HashSet<MemoryPayload>(ReferenceEqualityComparer.Instance);
        private readonly MemoryPayloadHolder _Holder = new MemoryPayloadHolder();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty.
        /// </summary>
        internal MemorySnapshotContent()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a record's content.
        /// </summary>
        /// <param name="record">Record.</param>
        internal void Add(BackupObjectRecord record)
        {
            InlineBytes += record.InlineContent?.Length ?? 0;
            List<MemoryPayload>? payloads = MemoryStore.PayloadsOf(record.HeldPieces);
            if (payloads == null) return;
            foreach (MemoryPayload payload in payloads)
            {
                if (_Seen.Add(payload)) Payloads.Add(payload);
            }
        }

        /// <summary>
        /// Hold the content. The caller has reserved <see cref="InlineBytes"/>.
        /// </summary>
        /// <param name="store">Store.</param>
        internal void Hold(MemoryStore store)
        {
            store.Accountant.AddStagedBytes(InlineBytes);
            store.Share(_Holder, Payloads);
        }

        /// <summary>
        /// Let the content go.
        /// </summary>
        /// <param name="store">Store.</param>
        internal void Release(MemoryStore store)
        {
            store.FileUses.Charge(-InlineBytes);
            store.Unshare(_Holder, Payloads);
        }

        #endregion
    }
}
