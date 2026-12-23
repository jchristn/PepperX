namespace PepperX.Core.Exceptions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A write whose acknowledgement waits for its manifest record (inline content, F21, or a caller's SyncManifest) is
    /// committed and readable, but the record did not reach the storage nodes in time (503 <c>StorageUnavailable</c>). The
    /// record stays queued in the database and the background manifest writer writes it. A client must not repeat a write
    /// that is not idempotent (an append): it has already happened. The context holds <c>Committed</c> (true),
    /// <c>ObjectId</c>, and <c>ChangeCounter</c>.
    /// </summary>
    public class ManifestPendingException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The committed object's ID.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// The committed version's change counter.
        /// </summary>
        public long ChangeCounter { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectId">The committed object's ID.</param>
        /// <param name="changeCounter">The committed version's change counter.</param>
        /// <param name="inner">Why the record could not be written.</param>
        public ManifestPendingException(long objectId, long changeCounter, Exception? inner)
            : base(ApiErrorEnum.StorageUnavailable, 503, MessageOf(objectId, changeCounter, inner))
        {
            ObjectId = objectId;
            ChangeCounter = changeCounter;
            Context = new Dictionary<string, object> { ["Committed"] = true, ["ObjectId"] = objectId, ["ChangeCounter"] = changeCounter };
        }

        #endregion

        #region Private-Methods

        private static string MessageOf(long objectId, long changeCounter, Exception? inner)
        {
            string reason = inner == null || String.IsNullOrWhiteSpace(inner.Message) ? "the storage nodes did not answer in time" : inner.Message.TrimEnd('.');
            return "The write is committed (object " + objectId + ", change counter " + changeCounter + ") and reads return it, but its manifest record "
                + "is not yet on the storage nodes (" + reason + "). The record stays queued and is written in the background; do not repeat the write.";
        }

        #endregion
    }
}
