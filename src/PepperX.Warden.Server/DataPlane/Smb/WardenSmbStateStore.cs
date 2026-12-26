namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;

    /// <summary>
    /// Share modes, byte-range locks, and delete marks of the files open over SMB through this Warden (FP10.1), shared by all of
    /// its connections. The state is in this process: another Warden replica, NFS, and a node's own SMB listener do not see it
    /// (docs/WARDEN_SMB.md, Limits). Files are keyed by container ID and object ID, and an ID names one tenant's container.
    /// Thread-safe.
    /// </summary>
    public sealed class WardenSmbStateStore
    {
        /// <summary>
        /// Files with state.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock) return _Files.Count;
            }
        }

        private readonly object _Lock = new object();
        private readonly Dictionary<OpenCifsSharedFileKey, WardenSmbStateEntry> _Files = new Dictionary<OpenCifsSharedFileKey, WardenSmbStateEntry>();
        private long _Version = 0;

        /// <summary>
        /// The state of a file.
        /// </summary>
        /// <param name="file">File.</param>
        /// <returns>The state; an empty one of version 0 when nothing is open. Never null.</returns>
        public OpenCifsSharedFileState Get(OpenCifsSharedFileKey file)
        {
            ArgumentNullException.ThrowIfNull(file);
            lock (_Lock) return Current(file);
        }

        /// <summary>
        /// Replace the state of a file when it is still the expected one.
        /// </summary>
        /// <param name="expected">The state the replacement was made from.</param>
        /// <param name="replacement">The new state.</param>
        /// <param name="deleteBy">Who marks the file for deletion, when the replacement does; else null.</param>
        /// <returns>False when the state changed meanwhile.</returns>
        internal bool TryReplace(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, WardenSmbSession? deleteBy)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(replacement);
            lock (_Lock)
            {
                if (Current(expected.Key).Version != expected.Version) return false;
                Put(replacement, deleteBy);
                return true;
            }
        }

        /// <summary>
        /// Wait until the state of a file differs from a version, or for a time.
        /// </summary>
        /// <param name="file">File.</param>
        /// <param name="version">Version last seen.</param>
        /// <param name="wait">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WaitAsync(OpenCifsSharedFileKey file, long version, TimeSpan wait, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            Task changed;
            lock (_Lock)
            {
                if (!_Files.TryGetValue(file, out WardenSmbStateEntry? entry) || entry.State.Version != version) return;
                changed = entry.Changed.Task;
            }

            try
            {
                await changed.WaitAsync(wait, token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
        }

        /// <summary>
        /// The session a file is deleted for: the one that marked it, or null.
        /// </summary>
        /// <param name="file">File.</param>
        /// <returns>The session, or null.</returns>
        internal WardenSmbSession? DeleteBy(OpenCifsSharedFileKey file)
        {
            lock (_Lock) return _Files.TryGetValue(file, out WardenSmbStateEntry? entry) ? entry.DeleteBy : null;
        }

        /// <summary>
        /// Drop the opens and locks of a connection that ended.
        /// </summary>
        /// <param name="instanceId">The connection's instance ID.</param>
        public void Release(string instanceId)
        {
            ArgumentException.ThrowIfNullOrEmpty(instanceId);
            lock (_Lock)
            {
                foreach (OpenCifsSharedFileKey key in new List<OpenCifsSharedFileKey>(_Files.Keys))
                {
                    OpenCifsSharedFileState state = _Files[key].State;
                    foreach (OpenCifsSharedOpen open in state.Opens)
                    {
                        if (!String.Equals(open.InstanceId, instanceId, StringComparison.Ordinal)) continue;
                        OpenCifsSharedFileState next = state.WithoutInstance(instanceId);
                        if (next.Opens.Count == 0 && next.IsDeletePending) next = next.WithDeletePending(false);
                        Put(next, null);
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Forget opens that may not hold share modes and byte-range locks any more, with their locks, so writers are not held
        /// up. Their handles stay open and are authorized call by call.
        /// </summary>
        /// <param name="openIds">Open IDs.</param>
        internal void Relax(IReadOnlySet<string> openIds)
        {
            ArgumentNullException.ThrowIfNull(openIds);
            if (openIds.Count == 0) return;
            lock (_Lock)
            {
                foreach (OpenCifsSharedFileKey key in new List<OpenCifsSharedFileKey>(_Files.Keys))
                {
                    OpenCifsSharedFileState state = _Files[key].State;
                    OpenCifsSharedFileState next = state;
                    foreach (OpenCifsSharedOpen open in state.Opens)
                    {
                        if (openIds.Contains(open.OpenId)) next = next.WithoutOpen(open.OpenId);
                    }

                    if (!ReferenceEquals(next, state)) Put(next, null);
                }
            }
        }

        private OpenCifsSharedFileState Current(OpenCifsSharedFileKey file)
        {
            return _Files.TryGetValue(file, out WardenSmbStateEntry? entry) ? entry.State : OpenCifsSharedFileState.CreateEmpty(file, 0);
        }

        private void Put(OpenCifsSharedFileState replacement, WardenSmbSession? deleteBy)
        {
            _Files.TryGetValue(replacement.Key, out WardenSmbStateEntry? entry);
            TaskCompletionSource<bool>? changed = entry?.Changed;
            if (replacement.IsEmpty)
            {
                _Files.Remove(replacement.Key);
            }
            else
            {
                _Version++;
                if (entry == null)
                {
                    entry = new WardenSmbStateEntry(replacement);
                    _Files[replacement.Key] = entry;
                }

                entry.State = replacement.WithVersion(_Version);
                entry.Changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!replacement.IsDeletePending) entry.DeleteBy = null;
                else if (deleteBy != null) entry.DeleteBy = deleteBy;
            }

            changed?.TrySetResult(true);
        }
    }
}
