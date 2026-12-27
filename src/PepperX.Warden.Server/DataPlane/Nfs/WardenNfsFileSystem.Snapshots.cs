namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions;
    using OpenNFS.Server.Abstractions.Capabilities;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Services;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Snapshots;

    /// <summary>
    /// Snapshots as <c>.snapshot/{name}</c> in every folder (archive/FILE_PROTOCOLS_PLAN.md FP25). Every call resolves and authorizes the
    /// live folder as any call on it would, and then <c>SnapshotContent:Read</c> on its container, so a snapshot shows nothing to a caller
    /// the live tree or the snapshot routes would refuse.
    /// </summary>
    public sealed partial class WardenNfsFileSystem
    {
        /// <summary>
        /// Identity scheme of what is in a snapshot.
        /// </summary>
        public const string SnapshotIdentityScheme = "pepperx-warden-snapshot";

        private const string _SnapshotOperation = "SNAPSHOT";
        private const ulong _SnapshotCookieMark = 1UL << 62;
        private const string _SnapshotReadOnly = "A snapshot is read-only.";
        private readonly WardenSnapshotTree _Snapshots;
        private readonly ConcurrentDictionary<string, WardenNfsOwner> _SnapshotOwners = new ConcurrentDictionary<string, WardenNfsOwner>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WardenNfsCachedKey> _ContainerKeys = new ConcurrentDictionary<string, WardenNfsCachedKey>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<ulong, string> _IdsByKey = new ConcurrentDictionary<ulong, string>();

        /// <summary>
        /// A container a client has used, by the key snapshot handles hold.
        /// </summary>
        /// <param name="containerKey">Key.</param>
        /// <returns>Its ID and names, or null.</returns>
        internal KeyValuePair<string, FrontendContainerName>? NameOfKey(ulong containerKey)
        {
            FrontendContainerName? name = _IdsByKey.TryGetValue(containerKey, out string? id) ? NameOf(id) : null;
            return name == null ? null : new KeyValuePair<string, FrontendContainerName>(id!, name);
        }

        // While folders have a .snapshot, no client may make a real one that would hide it. One made by another protocol does.
        private void RequireNameAllowed(string name)
        {
            if (_Settings().SnapshotDirectory && String.Equals(name, PepperXNfsFileSystem.SnapshotDirectoryName, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("'" + PepperXNfsFileSystem.SnapshotDirectoryName + "' is the folder of the snapshots here; no other may have the name.");
        }

        // The container of the principal's tenant a key stands for, or null.
        private async Task<FrontendContainer?> ContainerByKeyAsync(WardenNfsPrincipal principal, ulong containerKey, CancellationToken token)
        {
            string key = principal.TenantId + "/" + containerKey.ToString("x16", CultureInfo.InvariantCulture);
            long now = Environment.TickCount64;
            // Container IDs never change, so one that was found stands; one that was not is looked for again.
            if (!_ContainerKeys.TryGetValue(key, out WardenNfsCachedKey? cached) || (cached.ContainerId == null && now - cached.ReadMs >= _ContainerCacheMs))
            {
                cached = new WardenNfsCachedKey(null, now);
                string? continuation = null;
                while (cached.ContainerId == null)
                {
                    PepperX.Warden.Core.Requests.EnumerationQuery query = new PepperX.Warden.Core.Requests.EnumerationQuery { MaxResults = _MaxDirectoryBatch, ContinuationToken = continuation };
                    PepperX.Warden.Core.Responses.EnumerationResult<FrontendContainer> page = await _Database.Containers.EnumerateAsync(principal.TenantId, query, token).ConfigureAwait(false);
                    foreach (FrontendContainer container in page.Objects)
                    {
                        if (WardenNfsSnapshotSourceId.KeyOf(container.Id) == containerKey) cached = new WardenNfsCachedKey(container.Id, now);
                    }

                    if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                    continuation = page.ContinuationToken;
                }

                if (_ContainerKeys.Count >= _MaxCachedObjects) _ContainerKeys.Clear();
                _ContainerKeys[key] = cached;
            }

            return cached.ContainerId == null ? null : await ContainerAsync(principal, cached.ContainerId, token).ConfigureAwait(false);
        }

        // The live folder a snapshot is reached through, for a principal allowed the operation on it and the container's
        // snapshots; null when it is gone.
        private async Task<WardenNfsTarget?> SnapshotFolderAsync(WardenNfsSnapshotSourceId id, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, CancellationToken token)
        {
            if (!_Settings().SnapshotDirectory) return null;
            FrontendContainer? container = await ContainerByKeyAsync(principal, id.ContainerKey, token).ConfigureAwait(false);
            if (container == null) return null;
            WardenNfsTarget? live = await TryResolveAsync(WardenNfsSourceId.ForObject(container.Id, id.FolderId), principal, caller, operation, null, token).ConfigureAwait(false);
            if (live == null || !live.IsDirectory) return null;
            await AuthorizeAsync(principal, caller, _SnapshotOperation, container, null, token).ConfigureAwait(false);
            return live;
        }

        private async Task<FolderSnapshot?> SnapshotOfAsync(WardenNfsTarget live, Func<FolderSnapshot, bool> match, CancellationToken token)
        {
            foreach (FolderSnapshot folder in await _Snapshots.FoldersAsync(live.Container, live.ObjectId, token).ConfigureAwait(false))
            {
                if (match(folder)) return folder;
            }

            return null;
        }

        // The file or folder of a snapshot an identifier names; null when the live folder, the snapshot, or the object is gone.
        private async Task<WardenNfsSnapshotTarget?> TryResolveSnapshotAsync(WardenNfsSnapshotSourceId id, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, CancellationToken token)
        {
            WardenNfsTarget? live = await SnapshotFolderAsync(id, principal, caller, operation, token).ConfigureAwait(false);
            if (live == null || id.IsList) return null;
            FolderSnapshot? folder = await SnapshotOfAsync(live, snapshot => WardenNfsSnapshotSourceId.KeyOf(snapshot.SnapshotId) == id.SnapshotKey, token).ConfigureAwait(false);
            if (folder == null) return null;
            SnapshotFile? file = await _Snapshots.ReadAsync(live.Container, folder.SnapshotId, id.NodeId, token).ConfigureAwait(false);
            if (file == null || !WardenSnapshotTree.IsUnder(file.Path, folder.Path)) return null;
            return new WardenNfsSnapshotTarget(live, folder, file);
        }

        private async Task<WardenNfsTarget> RequireSnapshotListAsync(WardenNfsSnapshotSourceId id, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, CancellationToken token)
        {
            return await SnapshotFolderAsync(id, principal, caller, operation, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The folder whose snapshots these are no longer exists.", id.ToString());
        }

        private async Task<WardenNfsSnapshotTarget> RequireSnapshotDirectoryAsync(WardenNfsSnapshotSourceId id, WardenNfsPrincipal principal, NfsCallerContext? caller, string operation, int want, CancellationToken token)
        {
            WardenNfsSnapshotTarget target = await TryResolveSnapshotAsync(id, principal, caller, operation, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The snapshot, or the folder it was reached through, no longer exists.", id.ToString());
            if (target.File.Kind != FileKindEnum.Directory) throw new DirectoryNotFoundException("The object is not a folder.");
            Require(AsObject(target), want);
            return target;
        }

        // A file of a snapshot as an object, so that the live tree's own mode bit checks decide.
        private static WardenNfsTarget AsObject(WardenNfsSnapshotTarget target)
        {
            FileObject obj = new FileObject
            {
                ObjectId = target.File.ObjectId,
                Path = target.File.Path,
                Kind = target.File.Kind,
                SizeBytes = target.File.Attributes.SizeBytes ?? 0,
                FileAttributes = target.File.Attributes
            };
            return new WardenNfsTarget(target.Live.Container, obj, target.Live.Principal);
        }

        private NfsPathInfo SnapshotInfo(WardenNfsSnapshotTarget target)
        {
            SnapshotFile file = target.File;
            FileEntryAttributes attributes = file.Attributes;
            NfsPathKind kind = file.Kind == FileKindEnum.Directory ? NfsPathKind.Directory : file.Kind == FileKindEnum.Symlink ? NfsPathKind.SymbolicLink : NfsPathKind.File;
            int mode = ModeOf(attributes, kind == NfsPathKind.Directory ? _DefaultDirectoryMode : _DefaultFileMode);
            DateTime modified = attributes.ModifiedUtc ?? target.Folder.AsOfUtc;
            WardenNfsSnapshotSourceId id = new WardenNfsSnapshotSourceId(WardenNfsSnapshotSourceId.KeyOf(target.Live.Container.Id), target.Live.ObjectId, WardenNfsSnapshotSourceId.KeyOf(target.Folder.SnapshotId), file.NodeId);
            if (_SnapshotOwners.Count >= _MaxCachedObjects) _SnapshotOwners.Clear();
            _SnapshotOwners[id.ToString()] = new WardenNfsOwner(attributes.Uid ?? 0, attributes.Gid ?? 0, Environment.TickCount64);
            return new NfsPathInfo(
                id.ToString(),
                kind,
                kind == NfsPathKind.Directory ? (ulong)_DirectorySizeBytes : (ulong)Math.Max(0, attributes.SizeBytes ?? 0),
                TimeOf(attributes.AccessedUtc ?? modified),
                TimeOf(modified),
                TimeOf(attributes.ChangedUtc ?? modified),
                (uint)(mode & _ModeMask),
                IdentityOf(id))
            {
                LinkCount = (uint)Math.Max(kind == NfsPathKind.Directory ? _DirectoryLinks : 1, attributes.LinkCount ?? 1),
                FileId = SnapshotTreeNode.FileIdOf(target.Folder.SnapshotId, file.ObjectId, file.Path),
                Uid = (uint)(attributes.Uid ?? 0),
                Gid = (uint)(attributes.Gid ?? 0)
            };
        }

        private static DateTimeOffset TimeOf(DateTime value)
        {
            return new DateTimeOffset(value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc));
        }

        private static NfsFileHandleIdentity IdentityOf(WardenNfsSnapshotSourceId id)
        {
            return new NfsFileHandleIdentity(SnapshotIdentityScheme, id.ToString().Substring(WardenNfsSnapshotSourceId.Prefix.Length));
        }

        // The folder that lists the snapshots of a live folder.
        private async Task<NfsPathInfo> SnapshotListInfoAsync(WardenNfsTarget live, CancellationToken token)
        {
            DateTime changed = live.Container.CreatedUtc;
            ulong set = 0;
            foreach (FolderSnapshot folder in await _Snapshots.FoldersAsync(live.Container, live.ObjectId, token).ConfigureAwait(false))
            {
                set ^= WardenNfsSnapshotSourceId.KeyOf(folder.SnapshotId);
                if (folder.AsOfUtc > changed) changed = folder.AsOfUtc;
            }

            // As on a node: what is below a millisecond stands for which snapshots there are, so that the time moves with a deletion.
            changed = changed.AddTicks(-(changed.Ticks % TimeSpan.TicksPerMillisecond) + (long)(set % (ulong)TimeSpan.TicksPerMillisecond));
            DateTimeOffset time = TimeOf(changed);
            WardenNfsSnapshotSourceId id = new WardenNfsSnapshotSourceId(WardenNfsSnapshotSourceId.KeyOf(live.Container.Id), live.ObjectId);
            return new NfsPathInfo(id.ToString(), NfsPathKind.Directory, _DirectorySizeBytes, time, time, time, _PseudoMode, IdentityOf(id))
            {
                LinkCount = _DirectoryLinks,
                FileId = SnapshotTreeNode.ListFileIdOf(live.Container.Id, live.ObjectId)
            };
        }

        // The .snapshot of a live folder that has no real entry of the name, or null when it is off.
        private async Task<NfsPathInfo?> SnapshotDirectoryAsync(WardenNfsTarget live, string name, NfsCallerContext? caller, CancellationToken token)
        {
            if (!_Settings().SnapshotDirectory || !String.Equals(name, PepperXNfsFileSystem.SnapshotDirectoryName, StringComparison.Ordinal)) return null;
            await AuthorizeAsync(live.Principal, caller, _SnapshotOperation, live.Container, null, token).ConfigureAwait(false);
            return await SnapshotListInfoAsync(live, token).ConfigureAwait(false);
        }

        private Task<NfsGetPathInfoResponse> SnapshotPathInfoAsync(WardenNfsSnapshotSourceId id, NfsGetPathInfoRequest request)
        {
            return RunAsync("GETATTR", request.Caller, async principal =>
            {
                if (id.IsList)
                {
                    WardenNfsTarget? live = await SnapshotFolderAsync(id, principal, request.Caller, "GETATTR", request.CancellationToken).ConfigureAwait(false);
                    return new NfsGetPathInfoResponse(live == null ? Missing(id.ToString()) : await SnapshotListInfoAsync(live, request.CancellationToken).ConfigureAwait(false));
                }

                WardenNfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, principal, request.Caller, "GETATTR", request.CancellationToken).ConfigureAwait(false);
                return new NfsGetPathInfoResponse(target == null ? Missing(id.ToString()) : SnapshotInfo(target));
            });
        }

        private Task<NfsLookupPathResponse> SnapshotLookupAsync(WardenNfsSnapshotSourceId id, NfsLookupPathRequest request)
        {
            return RunAsync("LOOKUP", request.Caller, async principal =>
            {
                if (id.IsList)
                {
                    WardenNfsTarget live = await RequireSnapshotListAsync(id, principal, request.Caller, "LOOKUP", request.CancellationToken).ConfigureAwait(false);
                    FolderSnapshot? folder = await SnapshotOfAsync(live, snapshot => String.Equals(snapshot.Name, request.EntryName, StringComparison.Ordinal), request.CancellationToken).ConfigureAwait(false);
                    WardenNfsSnapshotTarget? top = folder == null ? null : await SnapshotTopAsync(live, folder, request.CancellationToken).ConfigureAwait(false);
                    return new NfsLookupPathResponse(top == null ? Missing(_AbsentId) : SnapshotInfo(top));
                }

                WardenNfsSnapshotTarget directory = await RequireSnapshotDirectoryAsync(id, principal, request.Caller, "LOOKUP", _PermissionExecute, request.CancellationToken).ConfigureAwait(false);
                if (!IsName(request.EntryName)) return new NfsLookupPathResponse(Missing(_AbsentId));
                SnapshotFile? child = await _Snapshots.LookupAsync(directory.Live.Container, directory.Folder.SnapshotId, Join(directory.File.Path, request.EntryName), request.CancellationToken).ConfigureAwait(false);
                return new NfsLookupPathResponse(child == null ? Missing(_AbsentId) : SnapshotInfo(directory.With(child)));
            });
        }

        // The top folder of a snapshot, or null when the snapshot has it no more.
        private async Task<WardenNfsSnapshotTarget?> SnapshotTopAsync(WardenNfsTarget live, FolderSnapshot folder, CancellationToken token)
        {
            SnapshotFile? top = await _Snapshots.LookupAsync(live.Container, folder.SnapshotId, folder.Path, token).ConfigureAwait(false);
            return top == null || top.Kind != FileKindEnum.Directory ? null : new WardenNfsSnapshotTarget(live, folder, top);
        }

        private Task<NfsReadDirectoryPageResponse> SnapshotPageAsync(WardenNfsSnapshotSourceId id, ulong cookie, int maximum, NfsCallerContext? caller, CancellationToken token)
        {
            return RunAsync("READDIR", caller, principal => SnapshotEntriesAsync(id, cookie, maximum, principal, caller, token));
        }

        // A page of a folder under .snapshot. Its cookies come from what the entries are, not from this replica, as on a node.
        private async Task<NfsReadDirectoryPageResponse> SnapshotEntriesAsync(WardenNfsSnapshotSourceId id, ulong cookie, int maximum, WardenNfsPrincipal principal, NfsCallerContext? caller, CancellationToken token)
        {
            int max = Math.Clamp(maximum, 1, _MaxDirectoryBatch);
            List<NfsDirectoryPageEntry> entries = new List<NfsDirectoryPageEntry>();
            if (id.IsList)
            {
                WardenNfsTarget live = await RequireSnapshotListAsync(id, principal, caller, "READDIR", token).ConfigureAwait(false);
                SortedDictionary<ulong, FolderSnapshot> ordered = new SortedDictionary<ulong, FolderSnapshot>();
                foreach (FolderSnapshot folder in await _Snapshots.FoldersAsync(live.Container, live.ObjectId, token).ConfigureAwait(false))
                    ordered.TryAdd((WardenNfsSnapshotSourceId.KeyOf(folder.SnapshotId) >> 2) | _SnapshotCookieMark, folder);
                foreach (KeyValuePair<ulong, FolderSnapshot> pair in ordered)
                {
                    if (pair.Key <= cookie) continue;
                    if (entries.Count == max) return new NfsReadDirectoryPageResponse(entries, false, 0UL);
                    WardenNfsSnapshotTarget? top = await SnapshotTopAsync(live, pair.Value, token).ConfigureAwait(false);
                    if (top != null) entries.Add(new NfsDirectoryPageEntry(pair.Value.Name, SnapshotInfo(top), pair.Key));
                }

                return new NfsReadDirectoryPageResponse(entries, true, 0UL);
            }

            WardenNfsSnapshotTarget directory = await RequireSnapshotDirectoryAsync(id, principal, caller, "READDIR", _PermissionRead, token).ConfigureAwait(false);
            SnapshotFileList? page = await _Snapshots.ListAsync(directory.Live.Container, directory.Folder.SnapshotId, directory.File.NodeId, SnapshotTreeService.TokenOf(cookie), max, token).ConfigureAwait(false);
            if (page == null) return NfsReadDirectoryPageResponse.InvalidCookie();
            foreach (SnapshotFile file in page.Objects)
                entries.Add(new NfsDirectoryPageEntry(file.Name, SnapshotInfo(directory.With(file)), SnapshotTreeService.CookieOf(file.NodeId)));
            return new NfsReadDirectoryPageResponse(entries, page.EndOfResults, 0UL);
        }

        private Task<NfsReadDirectoryResponse> SnapshotDirectoryEntriesAsync(WardenNfsSnapshotSourceId id, NfsReadDirectoryRequest request)
        {
            return RunAsync("READDIR", request.Caller, async principal =>
            {
                List<NfsDirectoryEntryInfo> entries = new List<NfsDirectoryEntryInfo>();
                ulong cookie = 0;
                while (true)
                {
                    NfsReadDirectoryPageResponse page = await SnapshotEntriesAsync(id, cookie, _MaxDirectoryBatch, principal, request.Caller, request.CancellationToken).ConfigureAwait(false);
                    foreach (NfsDirectoryPageEntry entry in page.Entries)
                    {
                        entries.Add(new NfsDirectoryEntryInfo(entry.Name, entry.PathInfo));
                        cookie = entry.Cookie;
                    }

                    if (page.EndOfDirectory || page.Entries.Count == 0) return new NfsReadDirectoryResponse(entries);
                }
            });
        }

        private Task<NfsReadFileResponse> SnapshotReadAsync(WardenNfsSnapshotSourceId id, NfsReadFileRequest request)
        {
            return RunAsync("READ", request.Caller, async principal =>
            {
                WardenNfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, principal, request.Caller, "READ", request.CancellationToken).ConfigureAwait(false);
                if (target == null || target.File.Kind == FileKindEnum.Directory || target.File.Kind == FileKindEnum.Symlink) return new NfsReadFileResponse(Array.Empty<byte>(), true, false);
                if (target.File.Kind == FileKindEnum.StructuredValue) throw new IOException("'" + target.File.Path + "' is a structured value; read it over the snapshot routes.");
                RequireData(AsObject(target), _PermissionRead);
                if (target.File.Kind != FileKindEnum.File || request.Offset > long.MaxValue) return new NfsReadFileResponse(Array.Empty<byte>(), true);
                int count = (int)Math.Min(request.Count, (uint)_Settings().MaxIoBytes);
                NfsNodeRead read = await _Snapshots.ReadDataAsync(target.Live.Container, target.Folder.SnapshotId, target.File.NodeId, (long)request.Offset, count, request.CancellationToken).ConfigureAwait(false);
                return new NfsReadFileResponse(read.Data, read.Eof);
            });
        }

        private Task<NfsReadSymbolicLinkResponse> SnapshotReadLinkAsync(WardenNfsSnapshotSourceId id, NfsReadSymbolicLinkRequest request)
        {
            return RunAsync("READLINK", request.Caller, async principal =>
            {
                WardenNfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, principal, request.Caller, "READLINK", request.CancellationToken).ConfigureAwait(false);
                return target == null
                    ? new NfsReadSymbolicLinkResponse(Missing(request.SourcePath), String.Empty)
                    : new NfsReadSymbolicLinkResponse(SnapshotInfo(target), target.File.Attributes.SymlinkTarget ?? String.Empty);
            });
        }

        private Task<NfsGetParentResponse> SnapshotParentAsync(WardenNfsSnapshotSourceId id, NfsGetParentRequest request)
        {
            return RunAsync("LOOKUPP", request.Caller, async principal =>
            {
                if (id.IsList)
                {
                    WardenNfsTarget? live = await SnapshotFolderAsync(id, principal, request.Caller, "LOOKUPP", request.CancellationToken).ConfigureAwait(false);
                    return new NfsGetParentResponse(live == null ? null : InfoOf(live.Container, live.Object));
                }

                WardenNfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, principal, request.Caller, "LOOKUPP", request.CancellationToken).ConfigureAwait(false);
                if (target == null) return new NfsGetParentResponse(null);
                if (target.IsTop) return new NfsGetParentResponse(await SnapshotListInfoAsync(target.Live, request.CancellationToken).ConfigureAwait(false));
                SnapshotFile? parent = await _Snapshots.LookupAsync(target.Live.Container, target.Folder.SnapshotId, ParentOf(target.File.Path), request.CancellationToken).ConfigureAwait(false);
                return new NfsGetParentResponse(parent == null ? null : SnapshotInfo(target.With(parent)));
            });
        }

        private async Task<NfsGetIdentityResponse> SnapshotIdentityAsync(WardenNfsSnapshotSourceId id, NfsGetIdentityRequest request)
        {
            if (id.IsList) return new NfsGetIdentityResponse("0", "0");
            // What a snapshot recorded does not change.
            if (_SnapshotOwners.TryGetValue(id.ToString(), out WardenNfsOwner? owner))
                return new NfsGetIdentityResponse(owner.Uid.ToString(CultureInfo.InvariantCulture), owner.Gid.ToString(CultureInfo.InvariantCulture));
            return await RunAsync("GETOWNER", request.Caller, async principal =>
            {
                WardenNfsSnapshotTarget target = await TryResolveSnapshotAsync(id, principal, request.Caller, "GETOWNER", request.CancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("The snapshot, or the folder it was reached through, no longer exists.", id.ToString());
                return new NfsGetIdentityResponse((target.File.Attributes.Uid ?? 0).ToString(CultureInfo.InvariantCulture), (target.File.Attributes.Gid ?? 0).ToString(CultureInfo.InvariantCulture));
            }).ConfigureAwait(false);
        }
    }
}
