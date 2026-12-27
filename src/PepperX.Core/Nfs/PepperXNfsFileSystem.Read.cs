namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;

    /// <summary>
    /// Attributes, lookups, listings, reads, parents, and object references.
    /// </summary>
    public sealed partial class PepperXNfsFileSystem
    {
        #region Private-Members

        private const string _AbsentId = "absent";
        private const int _MaxDirectoryBatch = 1000;
        private const int _CursorCookieOffset = 2;

        #endregion

        #region Public-Methods

        /// <summary>
        /// An object's attributes, or a missing answer when its ID names nothing (stale).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Attributes.</returns>
        public Task<NfsGetPathInfoResponse> GetPathInfoAsync(NfsGetPathInfoRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("GETATTR", request.Caller, async scope =>
            {
                if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId))
                    return new NfsGetPathInfoResponse(await SnapshotPathInfoAsync(snapshotId, request.Caller, scope, request.CancellationToken).ConfigureAwait(false));
                if (NfsSourceId.TryParse(request.SourcePath, out NfsSourceId id) && id.IsPseudo)
                {
                    NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
                    return new NfsGetPathInfoResponse(snapshot.IsPseudo(id.PseudoPath) ? PseudoInfo(id.PseudoPath) : Missing(request.SourcePath));
                }
                // OpenNFS checks that every export's folder exists before it answers MOUNT, under the mounting client's
                // context, so an export root's attributes are answered to any client; MOUNT then refuses one outside the
                // export's networks with ACCES, and every other request admits the caller first.
                NfsTarget? target = await TryResolveAsync(request.SourcePath, request.Caller, request.CancellationToken, true).ConfigureAwait(false);
                if (target == null) return new NfsGetPathInfoResponse(Missing(request.SourcePath));
                scope.Container = target.Served.Container.Name;
                return new NfsGetPathInfoResponse(await InfoOfAsync(target, request.CancellationToken).ConfigureAwait(false));
            });
        }

        /// <summary>
        /// A name in a folder. Needs search (x) permission on the folder.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The entry's attributes, or a missing answer.</returns>
        public Task<NfsLookupPathResponse> LookupPathAsync(NfsLookupPathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("LOOKUP", request.Caller, async scope =>
            {
                if (NfsSnapshotSourceId.TryParse(request.DirectorySourcePath, out NfsSnapshotSourceId snapshotId))
                    return new NfsLookupPathResponse(await SnapshotLookupAsync(snapshotId, request.EntryName, request.Caller, scope, request.CancellationToken).ConfigureAwait(false));
                if (NfsSourceId.TryParse(request.DirectorySourcePath, out NfsSourceId id) && id.IsPseudo)
                    return new NfsLookupPathResponse(await LookupPseudoAsync(id.PseudoPath, request.EntryName, request.Caller, request.CancellationToken).ConfigureAwait(false));
                NfsTarget directory = await ResolveDirectoryAsync(request.DirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                Require(directory, NfsPermissions.Execute);
                NfsObjectRecord? child = await LookupAsync(directory, request.EntryName, request.CancellationToken).ConfigureAwait(false);
                if (child == null)
                {
                    // Only where the folder holds no entry of that name: one made by another protocol comes first.
                    SnapshotTreeService? tree = String.Equals(request.EntryName, SnapshotDirectoryName, StringComparison.Ordinal) ? SnapshotTree : null;
                    return new NfsLookupPathResponse(tree == null ? Missing(_AbsentId) : await SnapshotListInfoAsync(tree, directory, request.CancellationToken).ConfigureAwait(false));
                }
                return new NfsLookupPathResponse(await InfoOfAsync(directory.Served, child, request.CancellationToken).ConfigureAwait(false));
            });
        }

        /// <summary>
        /// Every entry of a folder, for OpenNFS's own checks (such as whether a folder is empty before RMDIR).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Entries.</returns>
        public Task<NfsReadDirectoryResponse> ReadDirectoryAsync(NfsReadDirectoryRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("READDIR", request.Caller, async scope =>
            {
                List<NfsDirectoryEntryInfo> entries = new List<NfsDirectoryEntryInfo>();
                if (NfsSnapshotSourceId.TryParse(request.DirectorySourcePath, out NfsSnapshotSourceId snapshotId))
                {
                    ulong cookie = 0;
                    while (true)
                    {
                        NfsReadDirectoryPageResponse page = await SnapshotPageAsync(snapshotId, cookie, _MaxDirectoryBatch, request.Caller, scope, request.CancellationToken).ConfigureAwait(false);
                        foreach (NfsDirectoryPageEntry entry in page.Entries)
                        {
                            entries.Add(new NfsDirectoryEntryInfo(entry.Name, entry.PathInfo));
                            cookie = entry.Cookie;
                        }
                        if (page.EndOfDirectory || page.Entries.Count == 0) return new NfsReadDirectoryResponse(entries);
                    }
                }
                if (NfsSourceId.TryParse(request.DirectorySourcePath, out NfsSourceId id) && id.IsPseudo)
                {
                    NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
                    foreach (string name in VisibleChildren(snapshot, id.PseudoPath, request.Caller))
                        entries.Add(new NfsDirectoryEntryInfo(name, await LookupPseudoAsync(id.PseudoPath, name, request.Caller, request.CancellationToken).ConfigureAwait(false)));
                    return new NfsReadDirectoryResponse(entries);
                }
                NfsTarget directory = await ResolveDirectoryAsync(request.DirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                string? cursor = null;
                while (true)
                {
                    NfsDirectoryBatch batch = await _Files.NfsReadDirectoryAsync(directory.Served.Container, directory.Record.Entry, cursor, _MaxDirectoryBatch, request.CancellationToken).ConfigureAwait(false);
                    foreach (NfsObjectRecord record in batch.Entries)
                    {
                        entries.Add(new NfsDirectoryEntryInfo(record.Entry.Name, await InfoOfAsync(directory.Served, record, request.CancellationToken).ConfigureAwait(false)));
                        cursor = record.Cursor;
                    }
                    if (!batch.More || batch.Entries.Count == 0) break;
                }
                return new NfsReadDirectoryResponse(entries);
            });
        }

        /// <summary>
        /// One page of a folder (READDIR and READDIRPLUS). Needs read permission on the folder. Cookies are entry IDs in
        /// Durable mode, so a listing resumes on any controller and a name added or removed meanwhile never moves the others.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The page.</returns>
        public Task<NfsReadDirectoryPageResponse> ReadDirectoryPageAsync(NfsReadDirectoryPageRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("READDIR", request.Caller, async scope =>
            {
                if (NfsSnapshotSourceId.TryParse(request.DirectorySourcePath, out NfsSnapshotSourceId snapshotId))
                {
                    if (request.CookieVerifier != 0) return NfsReadDirectoryPageResponse.StaleCookieVerifier();
                    return await SnapshotPageAsync(snapshotId, request.Cookie, request.MaximumEntryCount, request.Caller, scope, request.CancellationToken).ConfigureAwait(false);
                }
                if (NfsSourceId.TryParse(request.DirectorySourcePath, out NfsSourceId id) && id.IsPseudo)
                    return await ReadPseudoPageAsync(id.PseudoPath, request).ConfigureAwait(false);
                NfsTarget directory = await ResolveDirectoryAsync(request.DirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                Require(directory, NfsPermissions.Read);
                ulong verifier = _NumericCursors ? 0UL : (ulong)_BootUtc.Ticks;
                string? cursor = null;
                if (request.Cookie != 0)
                {
                    if (request.CookieVerifier != 0 && request.CookieVerifier != verifier) return NfsReadDirectoryPageResponse.StaleCookieVerifier();
                    if (request.Cookie < NfsDirectoryPageEntry.MinimumCookie) return NfsReadDirectoryPageResponse.InvalidCookie();
                    if (_NumericCursors)
                    {
                        cursor = (request.Cookie - _CursorCookieOffset).ToString(CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        if (!_Cookies.TryGetValue(request.Cookie, out NfsCookieEntry? entry) || !String.Equals(entry.DirectoryId, request.DirectorySourcePath, StringComparison.Ordinal))
                            return NfsReadDirectoryPageResponse.InvalidCookie();
                        cursor = entry.Cursor;
                    }
                }
                int max = Math.Clamp(request.MaximumEntryCount, 1, _MaxDirectoryBatch);
                NfsDirectoryBatch batch = await _Files.NfsReadDirectoryAsync(directory.Served.Container, directory.Record.Entry, cursor, max, request.CancellationToken).ConfigureAwait(false);
                List<NfsDirectoryPageEntry> entries = new List<NfsDirectoryPageEntry>();
                foreach (NfsObjectRecord record in batch.Entries)
                {
                    NfsPathInfo info = await InfoOfAsync(directory.Served, record, request.CancellationToken).ConfigureAwait(false);
                    entries.Add(new NfsDirectoryPageEntry(record.Entry.Name, info, CookieOf(request.DirectorySourcePath, record)));
                }
                return new NfsReadDirectoryPageResponse(entries, !batch.More, verifier);
            });
        }

        /// <summary>
        /// Read a range of a file, its uncommitted writes on this controller included. Needs read permission (or execute,
        /// so a binary can be run), which the owner always has.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Bytes.</returns>
        public Task<NfsReadFileResponse> ReadFileAsync(NfsReadFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("READ", request.Caller, async scope =>
            {
                if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId)) return await SnapshotReadAsync(snapshotId, request, scope).ConfigureAwait(false);
                NfsTarget? target = await TryResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                if (target == null || target.Record.Entry.Kind != FsEntryKindEnum.File) return new NfsReadFileResponse(Array.Empty<byte>(), true, false);
                scope.Container = target.Served.Container.Name;
                RequireData(target, NfsPermissions.Read);
                if (target.Record.Row != null && target.Record.Row.ValueType != ValueTypeEnum.String)
                    throw new IOException("'" + target.Record.Entry.Path + "' is a structured value; read it over RESP or the value routes.");
                if (request.Offset > long.MaxValue) return new NfsReadFileResponse(Array.Empty<byte>(), true);
                // Reading first takes back what an SMB client caches of the file.
                FileReadResult read = await ChangeAsync(() => _Data.ReadAsync(target.ObjectId, (long)request.Offset, (int)Math.Min(request.Count, (uint)_Settings.Nfs.MaxIoBytes), request.CancellationToken)).ConfigureAwait(false);
                scope.BytesOut = read.Data.Length;
                return new NfsReadFileResponse(read.Data, read.Eof);
            });
        }

        /// <summary>
        /// A symbolic link's target.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Target.</returns>
        public Task<NfsReadSymbolicLinkResponse> ReadSymbolicLinkAsync(NfsReadSymbolicLinkRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("READLINK", request.Caller, async scope =>
            {
                if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId)) return await SnapshotReadLinkAsync(snapshotId, request, scope).ConfigureAwait(false);
                NfsTarget? target = await TryResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                if (target == null) return new NfsReadSymbolicLinkResponse(Missing(request.SourcePath), String.Empty);
                scope.Container = target.Served.Container.Name;
                NfsPathInfo info = await InfoOfAsync(target, request.CancellationToken).ConfigureAwait(false);
                if (target.Record.Entry.Kind != FsEntryKindEnum.Symlink) return new NfsReadSymbolicLinkResponse(info, String.Empty);
                string link = await _Files.NfsSymlinkTargetAsync(target.Record.Entry, request.CancellationToken).ConfigureAwait(false);
                return new NfsReadSymbolicLinkResponse(info, link);
            });
        }

        /// <summary>
        /// The folder an object is in: within an export mounted directly, none at the export's root; through the NFSv4
        /// pseudo-root, the pseudo folder above the export.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Parent, or none.</returns>
        public Task<NfsGetParentResponse> GetParentAsync(NfsGetParentRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("LOOKUPP", request.Caller, async scope =>
            {
                if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId)) return await SnapshotParentAsync(snapshotId, request, scope).ConfigureAwait(false);
                NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
                if (!NfsSourceId.TryParse(request.SourcePath, out NfsSourceId id)) return new NfsGetParentResponse(null);
                bool viaPseudo = String.Equals(request.ExportPath, PseudoRootExportPath, StringComparison.Ordinal);
                if (id.IsPseudo)
                {
                    if (id.PseudoPath.Length == 0) return new NfsGetParentResponse(null);
                    return new NfsGetParentResponse(PseudoInfo(ParentOf(id.PseudoPath)));
                }
                NfsTarget? target = await TryResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                if (target == null) return new NfsGetParentResponse(null);
                scope.Container = target.Served.Container.Name;
                if (target.ObjectId == target.Served.RootObjectId)
                {
                    if (!viaPseudo) return new NfsGetParentResponse(null);
                    return new NfsGetParentResponse(PseudoInfo(ParentOf(target.Served.Export.Name)));
                }
                long parentId = await _Files.NfsParentIdAsync(target.Served.Container, target.Record.Entry, request.CancellationToken).ConfigureAwait(false);
                if (parentId == 0) return new NfsGetParentResponse(null);
                NfsObjectRecord? parent = await LocateAsync(target.Served.Container, parentId, request.CancellationToken).ConfigureAwait(false);
                if (parent == null) return new NfsGetParentResponse(null);
                return new NfsGetParentResponse(await InfoOfAsync(target.Served, parent, request.CancellationToken).ConfigureAwait(false));
            });
        }

        /// <summary>
        /// Whether an object belongs to an export: every object and pseudo folder belongs to the pseudo-root; an object
        /// belongs to the export its identifier names.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Decision.</returns>
        public Task<NfsCheckExportMembershipResponse> CheckExportMembershipAsync(NfsCheckExportMembershipRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId))
            {
                // What is reached through a live folder's .snapshot is in the export that folder is in.
                bool inside = NfsSourceId.TryParse(request.ExportSourcePath, out NfsSourceId root) && (root.IsPseudo ? root.PseudoPath.Length == 0 : String.Equals(root.ExportId, snapshotId.ExportId, StringComparison.Ordinal));
                return Task.FromResult(new NfsCheckExportMembershipResponse(inside));
            }
            if (!NfsSourceId.TryParse(request.ExportSourcePath, out NfsSourceId export) || !NfsSourceId.TryParse(request.SourcePath, out NfsSourceId member))
                return Task.FromResult(new NfsCheckExportMembershipResponse(false));
            if (export.IsPseudo) return Task.FromResult(new NfsCheckExportMembershipResponse(export.PseudoPath.Length == 0));
            bool same = !member.IsPseudo && String.Equals(export.ExportId, member.ExportId, StringComparison.Ordinal);
            return Task.FromResult(new NfsCheckExportMembershipResponse(same));
        }

        /// <summary>
        /// The first NFSv4 open of an object: open a write-back session for it on this controller.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Acknowledgement.</returns>
        public Task<NfsObjectReferenceResponse> RetainObjectAsync(NfsObjectReferenceRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (NfsSourceId.TryParse(request.SourcePath, out NfsSourceId id) && !id.IsPseudo)
            {
                _Data.Open(id.ObjectId);
                Retain(id.ObjectId);
            }
            return Task.FromResult(NfsObjectReferenceResponse.Acknowledged);
        }

        /// <summary>
        /// The last NFSv4 close of an object (or its client's lease ended): commit and close its write-back session.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Acknowledgement.</returns>
        public async Task<NfsObjectReferenceResponse> ReleaseObjectAsync(NfsObjectReferenceRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (NfsSourceId.TryParse(request.SourcePath, out NfsSourceId id) && !id.IsPseudo)
            {
                try
                {
                    await _Data.CloseAsync(id.ObjectId, request.CancellationToken).ConfigureAwait(false);
                    await SettleTimesAsync(id.ObjectId, request.CancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is OutOfMemoryException))
                {
                    _Logging?.Debug(_Header + "closing object " + id.ObjectId + " after its last NFS open: " + ex.Message);
                }
                await ReleaseAsync(id.ObjectId, request.CancellationToken).ConfigureAwait(false);
                ForgetRead();
            }
            return NfsObjectReferenceResponse.Acknowledged;
        }

        /// <summary>
        /// The NFSv4 owner and group of an object, as numeric ids (clients with AUTH_SYS map them without an id mapper).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Owner and group.</returns>
        public async Task<NfsGetIdentityResponse> GetIdentityAsync(NfsGetIdentityRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (NfsSourceId.TryParse(request.SourcePath, out NfsSourceId id) && id.IsPseudo) return new NfsGetIdentityResponse("0", "0");
            if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId)) return await SnapshotIdentityAsync(snapshotId, request.CancellationToken).ConfigureAwait(false);
            if (_Owners.TryGetValue(request.SourcePath, out NfsOwnerCacheEntry? cached) && Environment.TickCount64 - cached.ReadMs < _OwnerCacheMs)
                return new NfsGetIdentityResponse(cached.Uid.ToString(CultureInfo.InvariantCulture), cached.Gid.ToString(CultureInfo.InvariantCulture));
            NfsTarget? target = await TryResolveAsync(request.SourcePath, null, request.CancellationToken).ConfigureAwait(false);
            if (target == null) throw new FileNotFoundException("The object no longer exists.", request.SourcePath);
            PosixAttributes posix = PosixOf(target.Served, target.Record);
            return new NfsGetIdentityResponse(posix.Uid.ToString(CultureInfo.InvariantCulture), posix.Gid.ToString(CultureInfo.InvariantCulture));
        }

        #endregion

        #region Private-Methods

        private async Task<NfsPathInfo> LookupPseudoAsync(string path, string name, NfsCallerContext? caller, CancellationToken token)
        {
            NfsExportSnapshot snapshot = await SnapshotAsync(token).ConfigureAwait(false);
            if (String.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOf('/') >= 0) return Missing(_AbsentId);
            string full = path.Length == 0 ? name : path + "/" + name;
            NfsServedExport? served = snapshot.ByName(full);
            if (served != null)
            {
                if (!Admits(served, caller))
                {
                    NoteRefused(served, caller);
                    return Missing(_AbsentId);
                }
                NfsObjectRecord? root = await LocateAsync(served.Container, served.RootObjectId, token).ConfigureAwait(false);
                if (root == null) return Missing(_AbsentId);
                return await InfoOfAsync(served, root, token).ConfigureAwait(false);
            }
            if (snapshot.IsPseudo(full) && snapshot.Below(full).Any(e => Admits(e, caller))) return PseudoInfo(full);
            return Missing(_AbsentId);
        }

        private async Task<NfsReadDirectoryPageResponse> ReadPseudoPageAsync(string path, NfsReadDirectoryPageRequest request)
        {
            NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
            List<string> names = VisibleChildren(snapshot, path, request.Caller);
            ulong verifier = NfsFileHandleCodec.KeyOf(String.Join("/", names));
            int start = 0;
            if (request.Cookie != 0)
            {
                if (request.CookieVerifier != verifier) return NfsReadDirectoryPageResponse.StaleCookieVerifier();
                if (request.Cookie < NfsDirectoryPageEntry.MinimumCookie || request.Cookie - NfsDirectoryPageEntry.MinimumCookie >= (ulong)names.Count)
                    return NfsReadDirectoryPageResponse.InvalidCookie();
                start = (int)(request.Cookie - NfsDirectoryPageEntry.MinimumCookie) + 1;
            }
            List<NfsDirectoryPageEntry> entries = new List<NfsDirectoryPageEntry>();
            int index = start;
            for (; index < names.Count && entries.Count < request.MaximumEntryCount; index++)
            {
                NfsPathInfo info = await LookupPseudoAsync(path, names[index], request.Caller, request.CancellationToken).ConfigureAwait(false);
                if (!info.Exists) continue;
                entries.Add(new NfsDirectoryPageEntry(names[index], info, NfsDirectoryPageEntry.MinimumCookie + (ulong)index));
            }
            return new NfsReadDirectoryPageResponse(entries, index >= names.Count, verifier);
        }

        // The cookie a listing resumes after: the entry ID in Durable mode; in Memory mode a number standing for the name.
        private ulong CookieOf(string directoryId, NfsObjectRecord record)
        {
            if (_NumericCursors && Int64.TryParse(record.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out long entryId) && entryId > 0)
                return (ulong)entryId + _CursorCookieOffset;
            ulong cookie = (ulong)Interlocked.Increment(ref _NextCookie);
            _Cookies[cookie] = new NfsCookieEntry(directoryId, record.Cursor);
            _CookieOrder.Enqueue(cookie);
            while (_CookieOrder.Count > _MaxCookieEntries && _CookieOrder.TryDequeue(out ulong oldest)) _Cookies.TryRemove(oldest, out _);
            return cookie;
        }

        // Reading data: the owner may always read and write what it opened (as knfsd's owner override); others need the bits.
        private void RequireData(NfsTarget target, int want)
        {
            if (!EnforceModeBits) return;
            PosixAttributes posix = PosixOf(target.Served, target.Record);
            if (target.Who.Uid == posix.Uid) return;
            if (NfsPermissions.Allows(target.Who, posix.Uid, posix.Gid, posix.Mode, want, false)) return;
            if (want == NfsPermissions.Read && NfsPermissions.Allows(target.Who, posix.Uid, posix.Gid, posix.Mode, NfsPermissions.Execute, false)) return;
            throw new UnauthorizedAccessException("Permission denied.");
        }

        private static string ParentOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? String.Empty : path.Substring(0, slash);
        }

        #endregion
    }
}
