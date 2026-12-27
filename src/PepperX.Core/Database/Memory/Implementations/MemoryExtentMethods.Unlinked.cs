namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// Unlink while open in Memory mode (archive/FILE_PROTOCOLS_PLAN.md F26, FP3.11): the deferral where a delete removes the last name,
    /// and commits to an object by its ID after that.
    /// </summary>
    public sealed partial class MemoryExtentMethods
    {
        #region Public-Methods

        /// <inheritdoc />
        public Task<ExtentReplaceResult> ReplaceUnlinkedAsync(Extent newExtent, string currentId, CancellationToken token = default)
        {
            if (newExtent == null) throw new ArgumentNullException(nameof(newExtent));
            if (String.IsNullOrEmpty(currentId)) throw new ArgumentNullException(nameof(currentId));
            if (newExtent.State != ExtentStateEnum.Unlinked) throw new ArgumentException("The new row of an unlinked object must be Unlinked.", nameof(newExtent));
            token.ThrowIfCancellationRequested();

            Extent? prior = _Store.Unlinked.GetRow(newExtent.ObjectId);
            if (prior == null || !String.Equals(prior.Id, currentId, StringComparison.Ordinal))
                throw new ConcurrentModificationException("Object " + newExtent.ObjectId + " changed or was freed while it was written; retry the operation.");
            ResolveMemoryPieces(newExtent);
            newExtent.InheritFrom(prior);
            newExtent.VersionId = Constants.NullVersionId;
            newExtent.Version = prior.Version + 1;
            if (newExtent.ContentForm == ContentFormEnum.Pieces && !newExtent.ExplicitEtag) newExtent.Etag = Helpers.ContentEtag.For(newExtent.ObjectId, newExtent.Version);
            Extent stored = MemoryStore.CopyExtent(newExtent);
            stored.State = ExtentStateEnum.Unlinked;
            // The new content is admitted against the memory limit and charged until the object is freed, as a named file's is.
            MemoryEntry entry = Prepare(newExtent);
            entry.MarkRemoved();
            _Store.Attribute(entry, null, MemoryHolderStateEnum.Pinned);
            Extent? replaced = _Store.Unlinked.Replace(stored, currentId, entry);
            if (replaced == null)
            {
                _Store.Unlinked.Freed?.Invoke(entry);
                throw new ConcurrentModificationException("Object " + newExtent.ObjectId + " changed or was freed while it was written; retry the operation.");
            }
            ReleaseDataRecords(newExtent);
            _Store.TombstoneUnlinked(replaced);

            ExtentReplaceResult result = new ExtentReplaceResult { Replaced = true };
            result.ReclaimedIds.Add(replaced.Id);
            return Task.FromResult(result);
        }

        #endregion

        #region Private-Methods

        // The last name of an unversioned key goes: tombstoned for the caller to reclaim, or, when a file client holds the
        // object open (F26), unlinked and kept. Caller holds the key's stripe.
        private ExtentCurrentDeleteResult RemoveOrUnlink(MemoryContainer container, MemoryEntry entry, ExtentCurrentDeleteResult result)
        {
            if (entry.ValueType == ValueTypeEnum.String && entry.Metadata.ObjectId > 0 && _Store.Unlinked.HasHandles(container.Id, entry.Metadata.ObjectId))
            {
                Extent? unlinked = _Store.UnlinkEntry(container, entry);
                if (unlinked == null) return result;
                result.Found = true;
                result.Deferred = true;
                return result;
            }
            Extent? tomb = _Store.TombstoneEntry(container, entry);
            if (tomb == null) return result;
            result.Found = true;
            result.Reclaimed.Add(tomb);
            return result;
        }

        #endregion
    }
}
