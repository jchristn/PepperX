namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Share modes, byte-range locks, and delete marks of the files open over SMB through this Warden (FP10.1, FP10.6). The nodes
    /// hold them, with those of other Wardens, of the nodes' own SMB and NFS servers, and of NFS through Warden, and decide every
    /// open and lock. This class remembers only what its own connections hold, to let it go when they end. While no node answers,
    /// every file looks taken: opens, locks, reads, and writes are refused or wait, and what is closed or unlocked meanwhile is
    /// told to the nodes later. Files are keyed by container ID and object ID, and an ID names one tenant's container.
    /// Thread-safe.
    /// </summary>
    public sealed class WardenSmbStateStore
    {
        /// <summary>
        /// Files on which connections of this Warden hold something.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock)
                {
                    int count = 0;
                    foreach (WardenSmbStateEntry entry in _Files.Values)
                    {
                        if (!entry.IsIdle) count++;
                    }

                    return count;
                }
            }
        }

        /// <summary>
        /// The registration connections made now belong to. Those of an earlier one hold nothing.
        /// </summary>
        internal int Generation
        {
            get
            {
                return Volatile.Read(ref _Generation);
            }
        }

        private const string _Header = "[WardenSmbState] ";
        // The version of a state shown while the real one is not known.
        private const long _BlockedVersion = Int64.MaxValue;
        private const string _RemotePrefix = "remote:";
        private const string _BlockedName = "remote:unreachable";
        // FILE_READ_DATA, FILE_WRITE_DATA, and DELETE.
        private const uint _AllAccess = 0x00010003U;
        private const int _SettleAttempts = 8;
        private const int _MaxMarks = 65536;
        private static readonly TimeSpan _RetryDelay = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan _SettleInterval = TimeSpan.FromSeconds(1);
        private readonly object _Lock = new object();
        private readonly Dictionary<OpenCifsSharedFileKey, WardenSmbStateEntry> _Files = new Dictionary<OpenCifsSharedFileKey, WardenSmbStateEntry>();
        private readonly ConcurrentDictionary<OpenCifsSharedFileKey, WardenSmbMark> _Marks = new ConcurrentDictionary<OpenCifsSharedFileKey, WardenSmbMark>();
        private readonly ConcurrentDictionary<string, string> _Containers = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly FileStateInstanceClient _Instance;
        private readonly LoggingModule? _Logging;
        private long _Sequence = 0;
        private int _Generation = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="instance">The SMB server's registration with the nodes.</param>
        /// <param name="logging">Logging, or null.</param>
        internal WardenSmbStateStore(FileStateInstanceClient instance, LoggingModule? logging)
        {
            _Instance = instance ?? throw new ArgumentNullException(nameof(instance));
            _Logging = logging;
        }

        /// <summary>
        /// Remember what the nodes call a container.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="backendName">Name on the nodes.</param>
        internal void NoteContainer(string containerId, string backendName)
        {
            if (!String.IsNullOrEmpty(backendName)) _Containers[containerId] = backendName;
        }

        /// <summary>
        /// Forget everything: the registration it was held under was lost, or is new.
        /// </summary>
        internal void Reset()
        {
            Interlocked.Increment(ref _Generation);
            lock (_Lock) _Files.Clear();
            _Marks.Clear();
        }

        /// <summary>
        /// The state of a file as one connection sees it.
        /// </summary>
        /// <param name="file">File.</param>
        /// <param name="generation">The connection's <see cref="Generation"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state. While it is not known, one in which the file is taken. Never null.</returns>
        internal Task<OpenCifsSharedFileState> GetAsync(OpenCifsSharedFileKey file, int generation, CancellationToken token)
        {
            // Not asynchronous itself: the mark of the flow must stay with the caller.
            ArgumentNullException.ThrowIfNull(file);
            OpenCifsSharedFileState? refused = CifsStateFlow.Read(file);
            return refused != null ? Task.FromResult(refused) : ReadAsync(file, generation, token);
        }

        /// <summary>
        /// Replace the state of a file when it is still the expected one.
        /// </summary>
        /// <param name="expected">The state the replacement was made from.</param>
        /// <param name="replacement">The new state.</param>
        /// <param name="deleteBy">Who marks the file for deletion, when the replacement does; else null.</param>
        /// <param name="generation">The connection's <see cref="Generation"/>.</param>
        /// <returns>False when the state changed meanwhile, or the nodes did not confirm the change: read it again.</returns>
        /// <exception cref="InvalidOperationException">The connection is of an earlier registration, and takes something new.</exception>
        internal async Task<bool> TryReplaceAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, WardenSmbSession? deleteBy, int generation)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(replacement);
            // Read in the flow of the CREATE.
            string? client = CifsStateFlow.ClientName();
            List<OpenCifsSharedOpen> opens = OwnOpens(replacement);
            List<OpenCifsSharedByteRangeLock> locks = OwnLocks(replacement, opens);
            List<OpenCifsSharedOpen> hadOpens = OwnOpens(expected);
            List<OpenCifsSharedByteRangeLock> hadLocks = OwnLocks(expected, hadOpens);
            bool adds = opens.Exists(o => expected.FindOpen(o.OpenId) == null) || Without(locks, hadLocks).Count > 0;
            bool lets = hadOpens.Exists(o => replacement.FindOpen(o.OpenId) == null) || Without(hadLocks, locks).Count > 0;
            if (generation != Generation)
            {
                if (adds || !lets) throw new InvalidOperationException("The SMB server registered with the nodes again; the connection must be made anew.");
                return true;
            }

            WardenSmbStateEntry entry = Rent(expected.Key);
            bool answered = false;
            try
            {
                await entry.Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (entry.Unsettled || expected.Version == _BlockedVersion)
                    {
                        // A close or an unlock never waits for the nodes. A mark for deletion that comes with it is not made.
                        if (adds || !lets) return false;
                        entry.Opens = entry.Opens.Count == 0 ? entry.Opens : Kept(entry.Opens, hadOpens, opens);
                        entry.Locks = Without(new List<OpenCifsSharedByteRangeLock>(entry.Locks), Without(hadLocks, locks));
                        entry.Locks = OwnedBy(entry.Locks, entry.Opens);
                        entry.Unsettled = true;
                        answered = true;
                        return true;
                    }

                    FileSmbStateRequest request = RequestOf(entry.File, FileSmbStateOperationEnum.Replace);
                    request.Version = expected.Version;
                    request.Sequence = Interlocked.Increment(ref _Sequence);
                    request.Opens = new List<FileSmbOpen>();
                    request.Locks = new List<FileSmbLock>();
                    string? instance = _Instance.InstanceId;
                    if (instance != null) Fill(request, instance, opens, locks);
                    foreach (FileSmbOpen open in request.Opens)
                    {
                        if (expected.FindOpen(LocalOpenId(open.OpenId) ?? String.Empty) == null) open.ClientName = client;
                    }
                    request.DeletePending = replacement.IsDeletePending;
                    bool marks = replacement.IsDeletePending && !expected.IsDeletePending;
                    if (marks) request.DeleteBy = MarkPrefix(instance) + request.Sequence.ToString(CultureInfo.InvariantCulture);
                    FileSmbStateResult? result = instance == null ? null : await _Instance.SmbAsync(request, true, CancellationToken.None).ConfigureAwait(false);
                    if (result == null)
                    {
                        // The change may have been made, or may still be on its way.
                        if (instance != null) entry.Unsettled = true;
                        return false;
                    }

                    answered = true;
                    if (result.Outcome == FileSmbStateOutcomeEnum.ShareConflict) CifsStateFlow.Refuse(expected.Key);
                    if (result.Outcome != FileSmbStateOutcomeEnum.Done) return false;
                    entry.Opens = opens;
                    entry.Locks = locks;
                    if (!replacement.IsDeletePending) _Marks.TryRemove(expected.Key, out _);
                    if (marks) Mark(expected.Key, new WardenSmbMark(request.DeleteBy!, deleteBy));
                    return true;
                }
                finally
                {
                    entry.Gate.Release();
                }
            }
            catch (FileStateDeniedException ex)
            {
                _Logging?.Debug(_Header + ex.Message);
                return false;
            }
            finally
            {
                Return(entry);
                // Whoever asked asks again at once.
                if (!answered) await Task.Delay(_RetryDelay).ConfigureAwait(false);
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
        internal async Task WaitAsync(OpenCifsSharedFileKey file, long version, TimeSpan wait, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            FileSmbStateResult? result = null;
            if (version != _BlockedVersion && _Containers.ContainsKey(file.VolumeId))
            {
                FileSmbStateRequest request = RequestOf(file, FileSmbStateOperationEnum.Wait);
                request.Version = version;
                request.WaitMs = (int)Math.Clamp(wait.TotalMilliseconds, 1, FileStateInstanceClient.MaxWaitMs);
                try
                {
                    result = await _Instance.SmbAsync(request, false, token).ConfigureAwait(false);
                }
                catch (FileStateDeniedException ex)
                {
                    _Logging?.Debug(_Header + ex.Message);
                }
            }

            if (result == null) await Task.Delay(wait < _RetryDelay ? wait : _RetryDelay, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The mark a file is deleted for.
        /// </summary>
        /// <param name="file">File.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mark, or null when another server of the cluster made it.</returns>
        /// <exception cref="IOException">No node answered.</exception>
        internal async Task<WardenSmbMark?> DeleteByAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            string? instance = _Instance.InstanceId;
            FileSmbStateResult? read = instance == null ? null : await _Instance.SmbAsync(RequestOf(file, FileSmbStateOperationEnum.Read), false, token).ConfigureAwait(false);
            if (read == null) throw new IOException("No node answered.");
            if (read.DeletePending && (read.DeleteBy == null || !read.DeleteBy.StartsWith(MarkPrefix(instance), StringComparison.Ordinal))) return null;
            if (read.DeleteBy != null && _Marks.TryGetValue(file, out WardenSmbMark? mark) && String.Equals(mark.Name, read.DeleteBy, StringComparison.Ordinal)) return mark;
            return new WardenSmbMark(read.DeleteBy ?? String.Empty, null);
        }

        /// <summary>
        /// Let go of the opens and locks of a connection that ended.
        /// </summary>
        /// <param name="instanceId">The connection's instance ID.</param>
        /// <returns>Task.</returns>
        internal Task ReleaseAsync(string instanceId)
        {
            ArgumentException.ThrowIfNullOrEmpty(instanceId);
            return LetGoAsync(open => String.Equals(open.InstanceId, instanceId, StringComparison.Ordinal));
        }

        /// <summary>
        /// Forget opens that may not hold share modes and byte-range locks any more, with their locks, so writers are not held
        /// up. Their handles stay open and are authorized call by call.
        /// </summary>
        /// <param name="openIds">Open IDs.</param>
        /// <returns>Task.</returns>
        internal Task RelaxAsync(IReadOnlySet<string> openIds)
        {
            ArgumentNullException.ThrowIfNull(openIds);
            return openIds.Count == 0 ? Task.CompletedTask : LetGoAsync(open => openIds.Contains(open.OpenId));
        }

        /// <summary>
        /// Let go of the byte-range locks taken through an open. They are kept nowhere but here and on the nodes.
        /// </summary>
        /// <param name="openId">Open, as OpenCIFS names it.</param>
        /// <returns>Task.</returns>
        internal async Task ReleaseLocksAsync(string openId)
        {
            ArgumentException.ThrowIfNullOrEmpty(openId);
            foreach (WardenSmbStateEntry entry in Entries(e => Contains(e.Opens, openId)))
            {
                lock (_Lock) entry.Users++;
                try
                {
                    await entry.Gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        List<OpenCifsSharedByteRangeLock> kept = new List<OpenCifsSharedByteRangeLock>(entry.Locks);
                        if (kept.RemoveAll(held => String.Equals(held.OwnerOpenId, openId, StringComparison.Ordinal)) == 0) continue;
                        entry.Locks = kept;
                        entry.Unsettled = true;
                    }
                    finally
                    {
                        entry.Gate.Release();
                    }

                    // When this fails, RunAsync does it later.
                    await SettleAsync(entry).ConfigureAwait(false);
                }
                finally
                {
                    Return(entry);
                }
            }
        }

        /// <summary>
        /// The library's name of an open that the nodes name for this Warden.
        /// </summary>
        /// <param name="nodeOpenId">Open ID on the nodes.</param>
        /// <returns>Open ID, or null when it is not of this Warden's registration.</returns>
        internal string? LocalOpenId(string? nodeOpenId)
        {
            string prefix = _Instance.InstanceId + "|";
            return nodeOpenId != null && nodeOpenId.StartsWith(prefix, StringComparison.Ordinal) ? nodeOpenId.Substring(prefix.Length) : null;
        }

        /// <summary>
        /// Tell the nodes what was let go while they did not answer, until cancelled.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task RunAsync(CancellationToken token)
        {
            using (PeriodicTimer timer = new PeriodicTimer(_SettleInterval))
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    if (_Instance.InstanceId == null) continue;
                    foreach (WardenSmbStateEntry entry in Entries(e => e.Unsettled))
                    {
                        if (!await SettleAsync(entry).ConfigureAwait(false)) break;
                    }
                }
            }
        }

        private async Task<OpenCifsSharedFileState> ReadAsync(OpenCifsSharedFileKey file, int generation, CancellationToken token)
        {
            WardenSmbStateEntry? entry = null;
            lock (_Lock)
            {
                if (generation == _Generation && _Files.TryGetValue(file, out entry)) entry.Users++;
            }

            try
            {
                if (generation != Generation || (entry != null && entry.Unsettled && !await SettleAsync(entry).ConfigureAwait(false))) return Blocked(file, entry);
                if (!_Containers.ContainsKey(file.VolumeId)) return Blocked(file, entry);
                string? instance = _Instance.InstanceId;
                FileSmbStateResult? read = instance == null ? null : await _Instance.SmbAsync(RequestOf(file, FileSmbStateOperationEnum.Read), false, token).ConfigureAwait(false);
                return read == null ? Blocked(file, entry) : StateOf(file, read, instance!);
            }
            catch (FileStateDeniedException ex)
            {
                _Logging?.Debug(_Header + ex.Message);
                return Blocked(file, entry);
            }
            finally
            {
                if (entry != null) Return(entry);
            }
        }

        // What the nodes hold for this Warden on a file becomes what they held and its connections still want. It takes nothing, so
        // it can always be done, and a change sent earlier that is still on its way is refused after it.
        private async Task<bool> SettleAsync(WardenSmbStateEntry entry)
        {
            await entry.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                for (int attempt = 0; attempt < _SettleAttempts; attempt++)
                {
                    if (!entry.Unsettled) return true;
                    string? instance = _Instance.InstanceId;
                    if (instance == null) return false;
                    FileSmbStateResult? read = await _Instance.SmbAsync(RequestOf(entry.File, FileSmbStateOperationEnum.Read), false, CancellationToken.None).ConfigureAwait(false);
                    if (read == null) return false;
                    OpenCifsSharedFileState state = StateOf(entry.File, read, instance);
                    List<OpenCifsSharedOpen> opens = OwnOpens(state);
                    int others = state.Opens.Count - opens.Count;
                    List<OpenCifsSharedByteRangeLock> locks = OwnLocks(state, opens);
                    opens.RemoveAll(o => !Contains(entry.Opens, o.OpenId));
                    locks = Without(locks, Without(locks, new List<OpenCifsSharedByteRangeLock>(entry.Locks)));
                    locks = OwnedBy(locks, opens);
                    FileSmbStateRequest request = RequestOf(entry.File, FileSmbStateOperationEnum.Replace);
                    request.Version = state.Version;
                    request.Sequence = Interlocked.Increment(ref _Sequence);
                    Fill(request, instance, opens, locks);
                    // Nobody is left to delete the file.
                    request.DeletePending = state.IsDeletePending && others + opens.Count > 0;
                    FileSmbStateResult? result = await _Instance.SmbAsync(request, true, CancellationToken.None).ConfigureAwait(false);
                    if (result == null) return false;
                    if (result.Outcome != FileSmbStateOutcomeEnum.Done) continue;
                    entry.Opens = opens;
                    entry.Locks = locks;
                    entry.Unsettled = false;
                    if (!request.DeletePending) _Marks.TryRemove(entry.File, out _);
                    return true;
                }

                return false;
            }
            catch (FileStateDeniedException ex)
            {
                // The container is gone, and what was held in it.
                _Logging?.Debug(_Header + ex.Message);
                entry.Opens = Array.Empty<OpenCifsSharedOpen>();
                entry.Locks = Array.Empty<OpenCifsSharedByteRangeLock>();
                entry.Unsettled = false;
                return true;
            }
            finally
            {
                entry.Gate.Release();
            }
        }

        private async Task LetGoAsync(Predicate<OpenCifsSharedOpen> gone)
        {
            foreach (WardenSmbStateEntry entry in Entries(e => Any(e.Opens, gone)))
            {
                lock (_Lock) entry.Users++;
                try
                {
                    await entry.Gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        List<OpenCifsSharedOpen> kept = new List<OpenCifsSharedOpen>(entry.Opens);
                        if (kept.RemoveAll(gone) == 0) continue;
                        entry.Opens = kept;
                        entry.Locks = OwnedBy(entry.Locks, kept);
                        entry.Unsettled = true;
                    }
                    finally
                    {
                        entry.Gate.Release();
                    }

                    // When this fails, RunAsync does it later.
                    await SettleAsync(entry).ConfigureAwait(false);
                }
                finally
                {
                    Return(entry);
                }
            }
        }

        private static string MarkPrefix(string? instance)
        {
            return instance + "|mark|";
        }

        // A mark whose file another server deletes stays here; when there are too many, the session that closes a file last answers
        // for its delete instead.
        private void Mark(OpenCifsSharedFileKey file, WardenSmbMark mark)
        {
            if (_Marks.Count >= _MaxMarks) _Marks.Clear();
            _Marks[file] = mark;
        }

        private List<WardenSmbStateEntry> Entries(Predicate<WardenSmbStateEntry> wanted)
        {
            lock (_Lock)
            {
                List<WardenSmbStateEntry> found = new List<WardenSmbStateEntry>();
                foreach (WardenSmbStateEntry entry in _Files.Values)
                {
                    if (wanted(entry)) found.Add(entry);
                }

                return found;
            }
        }

        private WardenSmbStateEntry Rent(OpenCifsSharedFileKey file)
        {
            lock (_Lock)
            {
                if (!_Files.TryGetValue(file, out WardenSmbStateEntry? entry))
                {
                    entry = new WardenSmbStateEntry(file);
                    _Files[file] = entry;
                }

                entry.Users++;
                return entry;
            }
        }

        private void Return(WardenSmbStateEntry entry)
        {
            lock (_Lock)
            {
                entry.Users--;
                if (entry.Users == 0 && entry.IsIdle && _Files.TryGetValue(entry.File, out WardenSmbStateEntry? current) && ReferenceEquals(current, entry)) _Files.Remove(entry.File);
            }
        }

        private FileSmbStateRequest RequestOf(OpenCifsSharedFileKey file, FileSmbStateOperationEnum operation)
        {
            return new FileSmbStateRequest
            {
                Operation = operation,
                Container = _Containers.TryGetValue(file.VolumeId, out string? name) ? name : throw new InvalidOperationException("Container " + file.VolumeId + " is not known."),
                // The IDs of files in snapshots have the top bit; object IDs never do.
                ObjectId = file.FileId > Int64.MaxValue ? 0 : (long)file.FileId,
                SnapshotFile = file.FileId > Int64.MaxValue ? SnapshotTreeNode.StateNameOf(file.FileId) : null
            };
        }

        // Another open uses the file, shares it with nobody, and holds a lock on all of it. Only letting go passes.
        private static OpenCifsSharedFileState Blocked(OpenCifsSharedFileKey file, WardenSmbStateEntry? entry)
        {
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            if (entry != null)
            {
                opens.AddRange(entry.Opens);
                locks.AddRange(OwnedBy(entry.Locks, opens));
            }

            opens.Add(new OpenCifsSharedOpen(_BlockedName, _BlockedName, _AllAccess, 0U, false, Smb2OplockLevel.None, Guid.Empty, null, Smb2LeaseState.None, false, false));
            locks.Add(new OpenCifsSharedByteRangeLock(_BlockedName, 0UL, UInt64.MaxValue, true));
            return new OpenCifsSharedFileState(file, _BlockedVersion, opens, locks, false);
        }

        private static OpenCifsSharedFileState StateOf(OpenCifsSharedFileKey file, FileSmbStateResult read, string instance)
        {
            string prefix = instance + "|";
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>(read.Opens.Count);
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>(read.Locks.Count);
            foreach (FileSmbOpen open in read.Opens)
            {
                bool own = String.Equals(open.InstanceId, instance, StringComparison.Ordinal) && open.OpenId.StartsWith(prefix, StringComparison.Ordinal);
                string id = own ? open.OpenId.Substring(prefix.Length) : open.OpenId;
                // OpenCIFS names an open after its connection: <instance>:<number>.
                int colon = id.LastIndexOf(':');
                string holder = own ? (colon > 0 ? id.Substring(0, colon) : id) : _RemotePrefix + open.InstanceId;
                Guid.TryParseExact(open.ClientGuid, "N", out Guid client);
                opens.Add(new OpenCifsSharedOpen(id, holder, open.DesiredAccess, open.ShareAccess, open.IsDirectory, Smb2OplockLevel.None, client, null, Smb2LeaseState.None, false, false));
            }

            foreach (FileSmbLock held in read.Locks)
            {
                bool own = held.OpenId.StartsWith(prefix, StringComparison.Ordinal);
                locks.Add(new OpenCifsSharedByteRangeLock(own ? held.OpenId.Substring(prefix.Length) : held.OpenId, held.Offset, held.Length, held.Exclusive));
            }

            return new OpenCifsSharedFileState(file, read.Version, opens, locks, read.DeletePending);
        }

        private static void Fill(FileSmbStateRequest request, string instance, IReadOnlyList<OpenCifsSharedOpen> opens, IReadOnlyList<OpenCifsSharedByteRangeLock> locks)
        {
            string prefix = instance + "|";
            request.Opens = new List<FileSmbOpen>(opens.Count);
            request.Locks = new List<FileSmbLock>(locks.Count);
            foreach (OpenCifsSharedOpen open in opens)
            {
                request.Opens.Add(new FileSmbOpen
                {
                    OpenId = prefix + open.OpenId,
                    InstanceId = instance,
                    DesiredAccess = open.DesiredAccess,
                    ShareAccess = open.ShareAccess,
                    IsDirectory = open.IsDirectory,
                    ClientGuid = open.ClientGuid.ToString("N")
                });
            }

            foreach (OpenCifsSharedByteRangeLock held in locks) request.Locks.Add(new FileSmbLock { OpenId = prefix + held.OwnerOpenId, Offset = held.Offset, Length = held.Length, Exclusive = held.IsExclusive });
        }

        private static List<OpenCifsSharedOpen> OwnOpens(OpenCifsSharedFileState state)
        {
            List<OpenCifsSharedOpen> own = new List<OpenCifsSharedOpen>();
            foreach (OpenCifsSharedOpen open in state.Opens)
            {
                if (!open.InstanceId.StartsWith(_RemotePrefix, StringComparison.Ordinal)) own.Add(open);
            }

            return own;
        }

        private static List<OpenCifsSharedByteRangeLock> OwnLocks(OpenCifsSharedFileState state, IReadOnlyList<OpenCifsSharedOpen> own)
        {
            return OwnedBy(state.Locks, own);
        }

        private static List<OpenCifsSharedByteRangeLock> OwnedBy(IReadOnlyList<OpenCifsSharedByteRangeLock> locks, IReadOnlyList<OpenCifsSharedOpen> opens)
        {
            List<OpenCifsSharedByteRangeLock> owned = new List<OpenCifsSharedByteRangeLock>();
            foreach (OpenCifsSharedByteRangeLock held in locks)
            {
                if (Contains(opens, held.OwnerOpenId)) owned.Add(held);
            }

            return owned;
        }

        // The opens left when those that are in before and not in after go.
        private static List<OpenCifsSharedOpen> Kept(IReadOnlyList<OpenCifsSharedOpen> opens, List<OpenCifsSharedOpen> before, List<OpenCifsSharedOpen> after)
        {
            List<OpenCifsSharedOpen> kept = new List<OpenCifsSharedOpen>();
            foreach (OpenCifsSharedOpen open in opens)
            {
                if (!Contains(before, open.OpenId) || Contains(after, open.OpenId)) kept.Add(open);
            }

            return kept;
        }

        // The locks less one of each of those removed.
        private static List<OpenCifsSharedByteRangeLock> Without(List<OpenCifsSharedByteRangeLock> locks, List<OpenCifsSharedByteRangeLock> removed)
        {
            List<OpenCifsSharedByteRangeLock> left = new List<OpenCifsSharedByteRangeLock>(locks);
            foreach (OpenCifsSharedByteRangeLock held in removed)
            {
                int index = left.FindIndex(l => l.Offset == held.Offset && l.Length == held.Length && l.IsExclusive == held.IsExclusive && String.Equals(l.OwnerOpenId, held.OwnerOpenId, StringComparison.Ordinal));
                if (index >= 0) left.RemoveAt(index);
            }

            return left;
        }

        private static bool Contains(IReadOnlyList<OpenCifsSharedOpen> opens, string openId)
        {
            foreach (OpenCifsSharedOpen open in opens)
            {
                if (String.Equals(open.OpenId, openId, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        private static bool Any(IReadOnlyList<OpenCifsSharedOpen> opens, Predicate<OpenCifsSharedOpen> wanted)
        {
            foreach (OpenCifsSharedOpen open in opens)
            {
                if (wanted(open)) return true;
            }

            return false;
        }
    }
}
