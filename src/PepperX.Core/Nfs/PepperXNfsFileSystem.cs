namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions;
    using OpenNFS.Server.Abstractions.Capabilities;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Core.FileState;
    using PepperX.Core.Exceptions;
    using SyslogLogging;

    /// <summary>
    /// PepperX as an OpenNFS file system (archive/FILE_PROTOCOLS_PLAN.md FP7.1): exports, filehandles, attributes, data, and the
    /// namespace, over the filesystem API, the file data path, and the export service. Source identifiers are opaque
    /// (<see cref="NfsSourceId"/>), so OpenNFS keys open, lock, and delegation state by the object's stable identity,
    /// <c>pepperx:{containerId}/{objectId}</c>, the same key the filesystem API's state routes use, which makes NFS state
    /// coherent with the REST API and across controllers. Mode bits are checked against the AUTH_SYS identity after the
    /// export's squash (F10, <c>Files.EnforceModeBits</c>).
    /// </summary>
    public sealed partial class PepperXNfsFileSystem : INfsFileSystem, INfsObjectIdentity, INfsDirectoryPaging, INfsAttributeMutation, INfsIdMapper, INfsAccessControl, INfsSpaceInformation
    {
        #region Public-Members

        /// <summary>
        /// Scheme of the stable identity OpenNFS keys NFS state by, shared with the filesystem API's state routes.
        /// </summary>
        public const string IdentityScheme = "pepperx";

        /// <summary>
        /// Records each request for analytics, or null.
        /// </summary>
        public NfsRequestRecorder? Recorder { get; set; } = null;

        #endregion

        #region Private-Members

        private const string _Header = "[NfsFrontend] ";
        private const int _DirectorySizeBytes = 4096;
        private const int _DirectoryLinks = 2;
        private const int _MaxCookieEntries = 262144;
        private const int _MaxRecentWrites = 65536;
        private const long _OwnerCacheMs = 2000;
        // How often the log names a client that an export refuses, and how many clients and exports that is remembered for.
        private const long _RefusalLogMs = 300000;
        private const int _MaxRefusals = 1024;
        // How often a file is read again because it was committed meanwhile.
        private const int _MaxReadsAgain = 4;
        private const int _OkStatus = 200;
        private const int _DelegatingVersion = 4;
        private const int _RefusedStatus = 403;
        private const int _NotFoundStatus = 404;
        private const int _BadRequestStatus = 400;
        private const int _ErrorStatus = 500;
        private readonly FileSystemApiService _Files;
        private readonly FileDataService _Data;
        private readonly NfsExportService _Exports;
        private readonly FsHandleService? _Handles;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly NfsFileHandleCodec _Codec;
        private readonly bool _NumericCursors;
        private readonly DateTime _BootUtc = DateTime.UtcNow;
        private readonly ConcurrentDictionary<long, long> _RecentWrites = new ConcurrentDictionary<long, long>();
        private readonly ConcurrentDictionary<string, NfsOwnerCacheEntry> _Owners = new ConcurrentDictionary<string, NfsOwnerCacheEntry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<ulong, NfsCookieEntry> _Cookies = new ConcurrentDictionary<ulong, NfsCookieEntry>();
        private readonly ConcurrentQueue<ulong> _CookieOrder = new ConcurrentQueue<ulong>();
        private readonly ConcurrentDictionary<(string Client, string ExportId), long> _Refusals = new ConcurrentDictionary<(string Client, string ExportId), long>();
        private readonly ConditionalWeakTable<NfsCallerContext, NfsRequestMemo> _Memos = new ConditionalWeakTable<NfsCallerContext, NfsRequestMemo>();
        private long _NextCookie = (long)NfsDirectoryPageEntry.MinimumCookie;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="files">Filesystem API.</param>
        /// <param name="data">File data path.</param>
        /// <param name="exports">Export service.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="fileHandleSecret">The cluster's filehandle secret.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="handles">Open handles, which keep a file removed while open; null makes its handle stale at once.</param>
        public PepperXNfsFileSystem(FileSystemApiService files, FileDataService data, NfsExportService exports, PepperXSettings settings, byte[] fileHandleSecret, LoggingModule? logging, FsHandleService? handles = null)
        {
            _Files = files ?? throw new ArgumentNullException(nameof(files));
            _Data = data ?? throw new ArgumentNullException(nameof(data));
            _Exports = exports ?? throw new ArgumentNullException(nameof(exports));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Codec = new NfsFileHandleCodec(fileHandleSecret ?? throw new ArgumentNullException(nameof(fileHandleSecret)));
            _Logging = logging;
            _Handles = handles;
            _NumericCursors = settings.GetMode() == ServerModeEnum.Durable;
            _Exports.Changed += (sender, args) => _Snapshot = null;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The NFS state file key of an object, as OpenNFS builds it from the identity this file system reports.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>File key.</returns>
        public static NfsFileHandleIdentity IdentityOf(string containerId, long objectId)
        {
            return new NfsFileHandleIdentity(IdentityScheme, containerId + "/" + objectId.ToString(CultureInfo.InvariantCulture));
        }

        #endregion

        #region Internal-Methods

        // Read every object again from here on, for the rest of the RPC: something was changed, or somebody was waited for.
        internal void ForgetRead()
        {
            NfsCallerContext? caller = NfsCallerContext.Current;
            if (caller != null && _Memos.TryGetValue(caller, out NfsRequestMemo? memo)) memo.Clear();
        }

        // An operation that reaches only the state store (OPEN, LOCK, ...), recorded by NfsStateRecorder. The container is known
        // when the file key is one of ours and an export serves it.
        internal void RecordState(string operation, int status, long start, string? fileKey, Activity? span, Exception? error)
        {
            string? container = null;
            FileStateObjectReference? file = fileKey != null ? NfsFrontend.ResolveStateFileKey(fileKey) : null;
            if (file != null) container = _Snapshot?.ContainerNameOf(file.ContainerId);
            RecordRequest(operation, status, start, 0, 0, container, null, span, error);
        }

        #endregion

        #region Private-Methods

        // Null for work that no RPC asked for.
        private NfsRequestMemo? Memo
        {
            get
            {
                NfsCallerContext? caller = NfsCallerContext.Current;
                return caller == null ? null : _Memos.GetValue(caller, _ => new NfsRequestMemo());
            }
        }

        private bool EnforceModeBits
        {
            get
            {
                return _Settings.Files.EnforceModeBits;
            }
        }

        // Run one request: translate PepperX errors to what OpenNFS maps, and record it.
        private async Task<T> RunAsync<T>(string operation, NfsCallerContext? caller, Func<NfsRequestScope, Task<T>> body)
        {
            long start = Stopwatch.GetTimestamp();
            NfsRequestScope scope = new NfsRequestScope();
            int status = _OkStatus;
            Exception? error = null;
            Activity? span = caller != null ? FileOperationTelemetry.Start(FileOperationTelemetry.Nfs, operation) : null;
            // NFSv3 has no part in delegations, so its changes count as those of any other protocol.
            using ChangeOrigin? origin = caller?.ProtocolVersion == _DelegatingVersion ? ChangeOrigin.BeginNfsV4() : null;
            try
            {
                return await body(scope).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Exception? translated = NfsErrors.Translate(ex);
                Exception thrown = translated ?? ex;
                status = ex is PepperXException px ? px.StatusCode : StatusOf(thrown);
                error = ex;
                if (translated != null) throw translated;
                throw;
            }
            finally
            {
                if (caller != null) RecordRequest(operation, status, start, scope.BytesIn, scope.BytesOut, scope.Container, ClientOf(caller)?.ToString(), span, error);
            }
        }

        private void RecordRequest(string operation, int status, long start, long bytesIn, long bytesOut, string? container, string? client, Activity? span, Exception? error)
        {
            long end = Stopwatch.GetTimestamp();
            FileOperationTelemetry.Record(FileOperationTelemetry.Nfs, operation, status, Stopwatch.GetElapsedTime(start, end), span, error);
            NfsRequestRecorder? recorder = Recorder;
            if (recorder == null) return;
            try
            {
                recorder(operation, status, start, end, bytesIn, bytesOut, container, client);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _Logging?.Debug(_Header + "analytics record failed: " + ex.Message);
            }
        }

        private static int StatusOf(Exception ex)
        {
            switch (ex)
            {
                case UnauthorizedAccessException: return _RefusedStatus;
                case FileNotFoundException:
                case DirectoryNotFoundException: return _NotFoundStatus;
                case ArgumentException: return _BadRequestStatus;
                default: return _ErrorStatus;
            }
        }

        private static IPAddress? ClientOf(NfsCallerContext? caller)
        {
            IPAddress? address = caller?.RemoteEndPoint?.Address;
            if (address != null && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return address;
        }

        // Refuse a caller the export does not admit: an address outside its client networks, or plain TCP when it requires TLS.
        private void Admit(NfsServedExport served, NfsCallerContext? caller)
        {
            if (caller == null) return;
            if (Admits(served, caller)) return;
            NoteRefused(served, caller);
            throw new UnauthorizedAccessException("Client " + (ClientOf(caller)?.ToString() ?? "unknown") + " may not use export '" + served.Export.Name + "'.");
        }

        // Say in the log which address an export refused. NFSv4 has no MOUNT, its clients see only that the name does not exist, and they
        // ask again and again, so each client and export is named once in a while.
        private void NoteRefused(NfsServedExport served, NfsCallerContext? caller)
        {
            if (_Logging == null) return;
            long now = Environment.TickCount64;
            (string Client, string ExportId) key = (ClientOf(caller)?.ToString() ?? "unknown", served.Export.Id);
            if (_Refusals.TryGetValue(key, out long last))
            {
                if (now - last < _RefusalLogMs || !_Refusals.TryUpdate(key, now, last)) return;
            }
            else
            {
                if (_Refusals.Count >= _MaxRefusals)
                {
                    foreach (KeyValuePair<(string Client, string ExportId), long> old in _Refusals)
                        if (now - old.Value >= _RefusalLogMs) _Refusals.TryRemove(old);
                    if (_Refusals.Count >= _MaxRefusals) return;
                }
                if (!_Refusals.TryAdd(key, now)) return;
            }
            _Logging.Info(_Header + "NFS access to " + served.ExportPath + " refused for " + key.Client + ": " + RefusalOf(served, caller));
        }

        private static string RefusalOf(NfsServedExport served, NfsCallerContext? caller)
        {
            return NfsExportService.Allows(served.Export, ClientOf(caller))
                ? "the export requires TLS"
                : "not in client networks " + String.Join(", ", served.Export.ClientNetworks);
        }

        private bool Admits(NfsServedExport served, NfsCallerContext? caller)
        {
            if (caller == null) return true;
            if (!NfsExportService.Allows(served.Export, ClientOf(caller))) return false;
            if (served.Export.RequireTls && caller.Transport != NfsTransportKind.Tls) return false;
            return true;
        }

        // The object a source identifier names, in the export it names, for a caller the export admits. Null when stale.
        private async Task<NfsTarget?> TryResolveAsync(string sourceId, NfsCallerContext? caller, CancellationToken token, bool rootWithoutAdmission = false)
        {
            if (!NfsSourceId.TryParse(sourceId, out NfsSourceId id) || id.IsPseudo) return null;
            NfsExportSnapshot snapshot = await SnapshotAsync(token).ConfigureAwait(false);
            NfsServedExport? served = snapshot.ById(id.ExportId);
            if (served == null) return null;
            if (!rootWithoutAdmission || id.ObjectId != served.RootObjectId) Admit(served, caller);
            NfsObjectRecord? record = await LocateAsync(served.Container, id.ObjectId, token).ConfigureAwait(false) ?? UnlinkedRecord(served.Container.Id, id.ObjectId);
            if (record == null) return null;
            return new NfsTarget(served, record, NfsCallerIdentity.Of(caller, served.Export));
        }

        // An object, read once for an RPC. A commit of its buffered writes since then makes what was read old.
        private async Task<NfsObjectRecord?> LocateAsync(Container container, long objectId, CancellationToken token)
        {
            NfsRequestMemo? memo = Memo;
            long id = objectId > 0 ? objectId : container.RootObjectId;
            NfsObjectRecord? record = memo?.Get(container.Id, id);
            if (record != null && !_Data.CommittedSince(id, record.Mark)) return record;
            record = await _Files.NfsLocateAsync(container, objectId, token).ConfigureAwait(false);
            if (record != null) memo?.Put(container.Id, record);
            return record;
        }

        // A name in a folder. Names are looked up each time; the object found is what the rest of the RPC asks for.
        private async Task<NfsObjectRecord?> LookupAsync(NfsTarget directory, string name, CancellationToken token)
        {
            NfsObjectRecord? child = await _Files.NfsLookupAsync(directory.Served.Container, directory.Record.Entry, name, token).ConfigureAwait(false);
            if (child != null && child.Entry.ObjectId > 0) Memo?.Put(directory.Served.Container.Id, child);
            return child;
        }

        // Do what changes something, or may wait for somebody else's change. What was read before is read again after it.
        private async Task<T> ChangeAsync<T>(Func<Task<T>> change)
        {
            try
            {
                return await change().ConfigureAwait(false);
            }
            finally
            {
                ForgetRead();
            }
        }

        private async Task<NfsTarget> ResolveAsync(string sourceId, NfsCallerContext? caller, CancellationToken token)
        {
            if (NfsSourceId.TryParse(sourceId, out NfsSourceId id) && id.IsPseudo)
                throw new UnauthorizedAccessException("The NFSv4 root joins exports; it holds nothing of its own to change.");
            // Every read looks for these before it comes here, so what is left would change one.
            if (NfsSnapshotSourceId.Is(sourceId)) throw new UnauthorizedAccessException(_SnapshotReadOnly);
            return await TryResolveAsync(sourceId, caller, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The object no longer exists; look it up again.", sourceId);
        }

        private async Task<NfsTarget> ResolveDirectoryAsync(string sourceId, NfsCallerContext? caller, CancellationToken token)
        {
            NfsTarget target = await ResolveAsync(sourceId, caller, token).ConfigureAwait(false);
            if (target.Record.Entry.Kind != FsEntryKindEnum.Directory) throw new DirectoryNotFoundException("The object is not a folder.");
            return target;
        }

        private static void RequireWritable(NfsTarget target)
        {
            if (target.Served.Export.ReadOnly) throw new UnauthorizedAccessException("Export '" + target.Served.Export.Name + "' is read-only.");
        }

        private void Require(NfsTarget target, int want)
        {
            if (!EnforceModeBits) return;
            PosixAttributes posix = PosixOf(target.Served, target.Record);
            bool directory = target.Record.Entry.Kind == FsEntryKindEnum.Directory;
            if (!NfsPermissions.Allows(target.Who, posix.Uid, posix.Gid, posix.Mode, want, directory))
                throw new UnauthorizedAccessException("Permission denied.");
        }

        // The attributes an object carries, or what it reports without a row of its own (the root, an implicit folder).
        private PosixAttributes PosixOf(NfsServedExport served, NfsObjectRecord record)
        {
            Container container = served.Container;
            if (record.Row == null)
            {
                FsRootAttributes? root = record.RootAttributes;
                return new PosixAttributes
                {
                    Mode = root?.Mode ?? container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode,
                    Uid = root?.Uid ?? container.DefaultUid ?? _Settings.Files.DefaultUid,
                    Gid = root?.Gid ?? container.DefaultGid ?? _Settings.Files.DefaultGid,
                    LinkCount = _DirectoryLinks,
                    AccessedUtc = root?.AccessedUtc ?? container.CreatedUtc,
                    ModifiedUtc = root?.ModifiedUtc ?? container.CreatedUtc,
                    ChangedUtc = root?.ChangedUtc ?? container.CreatedUtc,
                    BirthUtc = container.CreatedUtc,
                    DosAttributes = root?.DosAttributes ?? PosixAttributes.DosArchive
                };
            }
            PosixAttributes? stored = record.Row.Posix;
            if (stored != null) return stored;
            PosixAttributes defaults = PosixAttributes.Defaults;
            if (record.Entry.Kind == FsEntryKindEnum.Directory) defaults.Mode = container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode;
            return defaults;
        }

        private async Task<NfsPathInfo> InfoOfAsync(NfsTarget target, CancellationToken token)
        {
            return await InfoOfAsync(target.Served, target.Record, token).ConfigureAwait(false);
        }

        // A commit that ends after the row was read and before the buffer is looked at leaves neither with the new size: the file is
        // then read again. A client that took the old size would drop, or read as zeros, what lies past it.
        private async Task<NfsPathInfo> InfoOfAsync(NfsServedExport served, NfsObjectRecord record, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                NfsPathInfo info = await InfoOfRecordAsync(served, record, token).ConfigureAwait(false);
                if (attempt >= _MaxReadsAgain || record.Unlinked || record.Entry.Kind != FsEntryKindEnum.File || !_Data.CommittedSince(record.Entry.ObjectId, record.Mark)) return info;
                NfsObjectRecord? current = await _Files.NfsLocateAsync(served.Container, record.Entry.ObjectId, token).ConfigureAwait(false);
                if (current == null) return info;
                record = current;
            }
        }

        private async Task<NfsPathInfo> InfoOfRecordAsync(NfsServedExport served, NfsObjectRecord record, CancellationToken token)
        {
            FsEntry entry = record.Entry;
            long objectId = entry.ObjectId > 0 ? entry.ObjectId : served.Container.RootObjectId;
            string sourceId = NfsSourceId.ForObject(served.Export.Id, objectId);
            PosixAttributes posix = PosixOf(served, record);
            Extent? row = record.Row;
            NfsPathKind kind;
            ulong length;
            switch (entry.Kind)
            {
                case FsEntryKindEnum.Directory:
                    kind = NfsPathKind.Directory;
                    length = _DirectorySizeBytes;
                    break;
                case FsEntryKindEnum.Symlink:
                    kind = NfsPathKind.SymbolicLink;
                    length = (ulong)Math.Max(0, row?.SizeBytes ?? 0);
                    break;
                default:
                    kind = NfsPathKind.File;
                    length = (ulong)Math.Max(0, row?.SizeBytes ?? 0);
                    break;
            }
            DateTime fallback = row?.CreatedUtc ?? served.Container.CreatedUtc;
            DateTime modified = posix.ModifiedUtc ?? fallback;
            DateTime changed = posix.ChangedUtc ?? fallback;
            DateTime accessed = posix.AccessedUtc ?? row?.LastUpdateUtc ?? fallback;
            if (kind == NfsPathKind.File && _RecentWrites.TryGetValue(objectId, out long writtenTicks) && !_Data.HasBufferedWrites(objectId))
            {
                // Committed in the background: the stored times count again. A later change through a controller whose clock is
                // behind this one's would otherwise not show in the change attribute (FP12.2).
                if (_RecentWrites.TryRemove(new KeyValuePair<long, long>(objectId, writtenTicks)))
                {
                    NfsObjectRecord? committed = await _Files.NfsLocateAsync(served.Container, objectId, token).ConfigureAwait(false);
                    if (committed?.Row != null) return await InfoOfRecordAsync(served, committed, token).ConfigureAwait(false);
                }
            }
            if (kind == NfsPathKind.File && _RecentWrites.TryGetValue(objectId, out writtenTicks))
            {
                // Written UNSTABLE through this controller and maybe not committed yet: the size and times a client sees
                // include its own writes (read-your-writes), as the write-back buffer serves its reads.
                length = (ulong)Math.Max(0, await _Data.GetSizeAsync(objectId, token).ConfigureAwait(false));
                DateTime written = new DateTime(writtenTicks, DateTimeKind.Utc);
                if (written > modified) modified = written;
                if (written > changed) changed = written;
            }
            if (record.Unlinked) length = (ulong)Math.Max(0, await _Data.GetSizeAsync(objectId, token).ConfigureAwait(false));
            _Owners[sourceId] = new NfsOwnerCacheEntry(posix.Uid, posix.Gid, Environment.TickCount64);
            uint links = record.Unlinked ? 0U : (uint)Math.Max(kind == NfsPathKind.Directory ? _DirectoryLinks : 1, posix.LinkCount);
            return new NfsPathInfo(
                sourceId,
                kind,
                length,
                new DateTimeOffset(DateTime.SpecifyKind(accessed, DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(modified, DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(changed, DateTimeKind.Utc)),
                (uint)(posix.Mode & NfsPermissions.ModeMask),
                IdentityOf(served.Container.Id, objectId))
            {
                LinkCount = links,
                FileId = (ulong)objectId,
                Uid = (uint)posix.Uid,
                Gid = (uint)posix.Gid
            };
        }

        private static NfsPathInfo Missing(string sourceId)
        {
            return new NfsPathInfo(String.IsNullOrEmpty(sourceId) ? NfsSourceId.PseudoRoot : sourceId);
        }

        private void NoteWrite(long objectId)
        {
            _RecentWrites[objectId] = DateTime.UtcNow.Ticks;
            if (_RecentWrites.Count <= _MaxRecentWrites) return;
            long cutoff = DateTime.UtcNow.AddMilliseconds(-2.0 * _Settings.Files.WriteBackMaxAgeMs).Ticks;
            foreach (KeyValuePair<long, long> pair in _RecentWrites)
            {
                if (pair.Value < cutoff) _RecentWrites.TryRemove(pair.Key, out _);
            }
        }

        private void Forget(string sourceId)
        {
            _Owners.TryRemove(sourceId, out _);
        }

        #endregion
    }
}
