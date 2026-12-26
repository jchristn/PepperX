namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Files removed, or replaced by a rename, while NFSv4 clients hold them open (F26, RFC 8881 18.25 and 18.26): the handle keeps
    /// working until the last close. The handle that defers the delete is taken when the name goes, not at every OPEN, so opening
    /// and closing a file costs no database work.
    /// </summary>
    public sealed partial class PepperXNfsFileSystem
    {
        #region Private-Members

        private readonly object _RetainLock = new object();
        private readonly Dictionary<long, int> _Retained = new Dictionary<long, int>();
        private readonly Dictionary<long, NfsUnlinkedFile> _Unlinked = new Dictionary<long, NfsUnlinkedFile>();

        #endregion

        #region Private-Methods

        private void Retain(long objectId)
        {
            lock (_RetainLock)
            {
                _Retained.TryGetValue(objectId, out int count);
                _Retained[objectId] = count + 1;
            }
        }

        private async Task ReleaseAsync(long objectId, CancellationToken token)
        {
            NfsUnlinkedFile? unlinked = null;
            lock (_RetainLock)
            {
                if (!_Retained.TryGetValue(objectId, out int count)) return;
                if (count > 1)
                {
                    _Retained[objectId] = count - 1;
                    return;
                }
                _Retained.Remove(objectId);
                _Unlinked.Remove(objectId, out unlinked);
            }
            if (unlinked != null) await _Handles!.CloseAsync(unlinked.Handle, token).ConfigureAwait(false);
        }

        // Remove a name of a file. When NFSv4 clients hold the file open, its content outlives the name.
        private async Task<T> UnlinkAsync<T>(NfsObjectRecord? record, Func<Task<T>> remove, CancellationToken token)
        {
            NfsUnlinkedFile? held = record != null ? await HoldAsync(record, token).ConfigureAwait(false) : null;
            if (held == null) return await remove().ConfigureAwait(false);
            long objectId = held.Handle.ObjectId;
            bool kept = false;
            try
            {
                T result = await remove().ConfigureAwait(false);
                lock (_RetainLock)
                {
                    // Not when the last close came meanwhile, or when another name of the file went first.
                    if (_Retained.ContainsKey(objectId)) kept = _Unlinked.TryAdd(objectId, held);
                }
                return result;
            }
            finally
            {
                if (!kept) await _Handles!.CloseAsync(held.Handle, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task<NfsUnlinkedFile?> HoldAsync(NfsObjectRecord record, CancellationToken token)
        {
            long objectId = record.Entry.ObjectId;
            if (_Handles == null || !_Handles.Enabled || record.Entry.Kind != FsEntryKindEnum.File || objectId <= 0) return null;
            lock (_RetainLock)
            {
                if (!_Retained.ContainsKey(objectId) || _Unlinked.ContainsKey(objectId)) return null;
            }
            try
            {
                return new NfsUnlinkedFile(record.AsUnlinked(), await _Handles.OpenAsync(objectId, token).ConfigureAwait(false));
            }
            catch (ObjectNotFoundException)
            {
                return null;
            }
        }

        private NfsObjectRecord? UnlinkedRecord(string containerId, long objectId)
        {
            lock (_RetainLock)
            {
                return _Unlinked.TryGetValue(objectId, out NfsUnlinkedFile? file) && file.Handle.ContainerId == containerId ? file.Record : null;
            }
        }

        #endregion
    }
}
