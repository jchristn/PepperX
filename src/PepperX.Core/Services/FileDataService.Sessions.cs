namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Write sessions (archive/FILE_PROTOCOLS_PLAN.md FP2.8, F16, OQ14): in a versioned container one save adds one version. A session
    /// starts with an object's first commit on this controller; its later commits replace the version the first one made. It
    /// ends when the last handle opened with <see cref="Open"/> closes, or, with no handle open (NFSv3), after
    /// <c>Files.WriteBackMaxAgeMs</c> without a write or commit.
    /// </summary>
    public sealed partial class FileDataService
    {
        #region Public-Methods

        /// <summary>
        /// Note an open handle on the object (NFSv4 <c>OPEN</c>, SMB <c>CREATE</c>): its write session lasts until the last
        /// handle closes.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        public void Open(long objectId)
        {
            ThrowIfDisposed();
            FileWriteSession session = _Sessions.GetOrAdd(objectId, _ => new FileWriteSession());
            lock (session)
            {
                session.OpenCount++;
                session.LastActivity = Stopwatch.GetTimestamp();
            }
        }

        /// <summary>
        /// Close a handle (NFSv4 <c>CLOSE</c>, SMB <c>CLOSE</c>): the object's buffered writes are committed before it returns,
        /// and the write session ends with the last handle, so the next save adds a new version.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="modifiedUtc">Modification time the commit gives the object, or null for the time of the commit.</param>
        /// <returns>The committed state.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<FileCommitResult> CloseAsync(long objectId, CancellationToken token = default, DateTime? modifiedUtc = null)
        {
            FileCommitResult committed;
            try
            {
                committed = await FlushAsync(objectId, "close", token, modifiedUtc).ConfigureAwait(false);
            }
            finally
            {
                FileWriteSession? session;
                if (_Sessions.TryGetValue(objectId, out session))
                {
                    bool end;
                    lock (session)
                    {
                        if (session.OpenCount > 0) session.OpenCount--;
                        end = session.OpenCount == 0;
                    }
                    if (end) _Sessions.TryRemove(new KeyValuePair<long, FileWriteSession>(objectId, session));
                }
            }
            return committed;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The version the object's write session made on this controller, or null when it has no session.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>Version ID, or null.</returns>
        internal string? SessionVersionId(long objectId)
        {
            FileWriteSession? session;
            return _Sessions.TryGetValue(objectId, out session) ? session.VersionId : null;
        }

        #endregion

        #region Private-Methods

        private void TouchSession(long objectId)
        {
            FileWriteSession? session;
            if (!_Sessions.TryGetValue(objectId, out session)) return;
            lock (session)
            {
                session.LastActivity = Stopwatch.GetTimestamp();
            }
        }

        // Sessions with no open handle (NFSv3) end after maxAgeMs without a write or commit, once nothing is buffered.
        private void EndIdleSessions(int maxAgeMs)
        {
            foreach (KeyValuePair<long, FileWriteSession> entry in _Sessions)
            {
                FileWriteSession session = entry.Value;
                bool end;
                lock (session)
                {
                    end = session.OpenCount == 0 && session.IdleMs >= maxAgeMs;
                }
                if (!end) continue;
                FileDirtyObject? dirty;
                if (_Dirty.TryGetValue(entry.Key, out dirty) && dirty.Ranges.Count > 0) continue;
                _Sessions.TryRemove(entry);
            }
        }

        #endregion
    }
}
