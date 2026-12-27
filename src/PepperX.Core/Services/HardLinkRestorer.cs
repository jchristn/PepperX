namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;

    /// <summary>
    /// Brings hard links back as they were captured (archive/FILE_PROTOCOLS_PLAN.md FP4.9) while a snapshot restore, a rollback, a clone, or a
    /// backup restore writes records into one container. The first record of an object with several names is restored as a file;
    /// each other name is then linked to it. A live name that shares an object with a name the record does not know is separated
    /// first, so that restoring one file never changes another. Used by one operation at a time; not thread-safe.
    /// </summary>
    internal sealed class HardLinkRestorer
    {
        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectDeleteService _Deletes;
        private readonly Container _Target;
        private readonly Func<BackupObjectRecord, string, bool>? _WasRestored;
        private readonly HashSet<string> _Restored = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for one operation.
        /// </summary>
        /// <param name="db">Database driver.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="target">Container that is written.</param>
        /// <param name="wasRestored">For a job, which another controller may finish: whether another name of a record was already
        /// restored, told from the job's saved progress. Null for an operation that one controller does alone.</param>
        internal HardLinkRestorer(IMetadataDatabaseDriver db, ObjectDeleteService deletes, Container target, Func<BackupObjectRecord, string, bool>? wasRestored = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Target = target ?? throw new ArgumentNullException(nameof(target));
            _WasRestored = wasRestored;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Note that a record's key now holds what the record holds, so that the object's other names are linked to it.
        /// </summary>
        /// <param name="record">Record.</param>
        internal void Restored(BackupObjectRecord record)
        {
            if (record.Links != null && record.Links.Count > 0) _Restored.Add(record.Key);
        }

        /// <summary>
        /// The name a record's key is to be linked to: another name of the same object that this operation restored, or that still
        /// holds the captured version in the container the record came from. Null when the record has to be restored itself.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The name, or null.</returns>
        internal async Task<string?> SourceOfAsync(BackupObjectRecord record, CancellationToken token)
        {
            if (_Db.Namespace == null || record.Links == null || record.Links.Count == 0 || record.IsDeleteMarker || record.State != ExtentStateEnum.Active) return null;
            foreach (string name in record.Links)
            {
                if (_Restored.Contains(name)) return name;
                if (_WasRestored == null || !_WasRestored(record, name)) continue;
                // Unless somebody deleted it since.
                FsEntry? there = await _Db.Namespace.LookupAsync(_Target.Id, name, token).ConfigureAwait(false);
                if (there != null && there.Kind == FsEntryKindEnum.File) return name;
            }
            if (record.ObjectId <= 0 || !String.Equals(_Target.Id, record.ContainerId, StringComparison.Ordinal)) return null;
            foreach (string name in record.Links)
            {
                Extent? live = await _Db.Extents.ReadActiveAsync(_Target.Id, name, token).ConfigureAwait(false);
                if (live != null && live.ObjectId == record.ObjectId && IsUnchanged(live, record)) return name;
            }
            return null;
        }

        /// <summary>
        /// Whether two names refer to one live object.
        /// </summary>
        /// <param name="first">Name.</param>
        /// <param name="second">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when they do.</returns>
        internal async Task<bool> AreOneObjectAsync(string first, string second, CancellationToken token)
        {
            FsEntry? a = await _Db.Namespace!.LookupAsync(_Target.Id, first, token).ConfigureAwait(false);
            FsEntry? b = await _Db.Namespace!.LookupAsync(_Target.Id, second, token).ConfigureAwait(false);
            return a != null && b != null && a.ObjectId > 0 && a.ObjectId == b.ObjectId;
        }

        /// <summary>
        /// Make a record's key another name of the object a name holds, replacing the file the key holds now.
        /// </summary>
        /// <param name="source">Name from <see cref="SourceOfAsync"/>.</param>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the name was linked; false when it already was.</returns>
        internal async Task<bool> LinkAsync(string source, BackupObjectRecord record, CancellationToken token)
        {
            bool linked = await LinkNameAsync(source, record.Key, token).ConfigureAwait(false);
            Restored(record);
            return linked;
        }

        /// <summary>
        /// Make a key another name of the object a name holds, replacing the file the key holds now.
        /// </summary>
        /// <param name="source">Existing name.</param>
        /// <param name="name">Key to link.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="removed">Called when the file the key held is gone and the key is not linked yet, or null.</param>
        /// <returns>True when the name was linked; false when it already was.</returns>
        internal async Task<bool> LinkNameAsync(string source, string name, CancellationToken token, Func<Task>? removed = null)
        {
            if (await AreOneObjectAsync(source, name, token).ConfigureAwait(false)) return false;
            // Before anything is removed for it.
            if (await _Db.Namespace!.LookupAsync(_Target.Id, source, token).ConfigureAwait(false) == null) throw new InvalidOperationException("the file it is a name of was not restored.");
            FsEntry? existing = await _Db.Namespace!.LookupAsync(_Target.Id, name, token).ConfigureAwait(false);
            if (existing != null)
            {
                if (existing.Kind == FsEntryKindEnum.Directory) throw new InvalidOperationException("the name is a folder.");
                await JobFence.BeforeRecordAsync(() => RemoveNameAsync(name, token)).ConfigureAwait(false);
                if (removed != null) await removed().ConfigureAwait(false);
            }
            await _Db.Namespace.LinkAsync(_Target.Id, source, name, null, token).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Whether the live object under a record's key has a name the captured object did not have.
        /// </summary>
        /// <param name="live">Live row of the key, or null.</param>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it has.</returns>
        internal async Task<bool> HasOtherNamesAsync(Extent? live, BackupObjectRecord record, CancellationToken token)
        {
            if (_Db.Namespace == null || live == null || live.ObjectId <= 0 || live.Posix == null || live.Posix.LinkCount <= 1) return false;
            // A record from before snapshots recorded links says only how many names there were.
            if (record.Links == null && record.Posix != null && record.Posix.LinkCount > 1) return false;
            foreach (string name in await _Db.Namespace.NamesOfAsync(_Target.Id, live.ObjectId, token).ConfigureAwait(false))
            {
                if (String.Equals(name, record.Key, StringComparison.Ordinal)) continue;
                if (record.Links == null || !record.Links.Contains(name)) return true;
            }
            return false;
        }

        /// <summary>
        /// Before a record is written: when the live object under its key also has a name the captured object did not have, take the
        /// key off that object, so that the write goes to a file of its own and the other name keeps what it holds.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task SeparateAsync(BackupObjectRecord record, CancellationToken token)
        {
            if (_Db.Namespace == null || record.IsDeleteMarker || record.State != ExtentStateEnum.Active) return;
            Extent? live = await _Db.Extents.ReadActiveAsync(_Target.Id, record.Key, token).ConfigureAwait(false);
            if (!await HasOtherNamesAsync(live, record, token).ConfigureAwait(false)) return;
            // The write of the record follows, and with it the job's progress.
            await JobFence.BeforeRecordAsync(() => _Db.Namespace.UnlinkNameAsync(_Target.Id, record.Key, token)).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Whether another name of the captured object still holds the captured version. In Memory mode each name has a row of its own,
        // so the content and what describes it are compared.
        private static bool IsUnchanged(Extent live, BackupObjectRecord record)
        {
            if (live.Version == record.Version && String.Equals(live.Id, record.ExtentId, StringComparison.Ordinal)) return true;
            if (live.StorageDriver != StorageDriverTypeEnum.Memory || live.ValueType != record.ValueType || live.SizeBytes != record.SizeBytes) return false;
            bool content = !String.IsNullOrEmpty(live.Sha256)
                ? String.Equals(live.Sha256, record.Sha256, StringComparison.OrdinalIgnoreCase)
                : String.IsNullOrEmpty(record.Sha256) && !String.IsNullOrEmpty(live.Etag) && String.Equals(live.Etag, record.Etag, StringComparison.Ordinal);
            return content && String.Equals(live.ContentType, record.ContentType, StringComparison.Ordinal) && live.HasMetadataObject == record.HasMetadataObject && live.ExpiresUtc == record.ExpiresUtc
                && new HashSet<string>(live.Labels, StringComparer.Ordinal).SetEquals(record.Labels)
                && live.Tags.Count == record.Tags.Count && new HashSet<KeyValuePair<string, string>>(live.Tags).SetEquals(record.Tags);
        }

        // One name of an object with others goes alone; a last name takes the object with it.
        private async Task RemoveNameAsync(string name, CancellationToken token)
        {
            if (await _Db.Namespace!.UnlinkNameAsync(_Target.Id, name, token).ConfigureAwait(false)) return;
            await _Deletes.DeleteAsync(_Target.Name, name, token).ConfigureAwait(false);
        }

        #endregion
    }
}
