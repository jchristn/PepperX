namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Attributes, lookups, listings, reads, parents, and owners.
    /// </summary>
    public sealed partial class WardenNfsFileSystem
    {
        /// <summary>
        /// An object's attributes (GETATTR; <c>Object:Read</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The attributes, or a missing answer when the object is stale.</returns>
        public Task<NfsGetPathInfoResponse> GetPathInfoAsync(NfsGetPathInfoRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotPathInfoAsync(old, request);

            // The root that joins containers holds nothing; its attributes answer without an identity, so OpenNFS can check the
            // export list it is in for any caller (MOUNT EXPORT, NFSv4 PUTROOTFH).
            if (WardenNfsSourceId.TryParse(request.SourcePath, out WardenNfsSourceId id) && id.IsPseudo) return Task.FromResult(new NfsGetPathInfoResponse(PseudoInfo()));
            return RunAsync("GETATTR", request.Caller, async principal =>
            {
                WardenNfsTarget? target = await TryResolveAsync(request.SourcePath, principal, request.Caller, "GETATTR", null, request.CancellationToken).ConfigureAwait(false);
                if (target == null) return new NfsGetPathInfoResponse(Missing(request.SourcePath));
                return new NfsGetPathInfoResponse(InfoOf(target.Container, target.Object));
            });
        }

        /// <summary>
        /// A name in a folder (LOOKUP; <c>Object:Read</c>). In the pseudo root, the names are the containers the caller may mount.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The entry, or a missing answer.</returns>
        public Task<NfsLookupPathResponse> LookupPathAsync(NfsLookupPathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.DirectorySourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotLookupAsync(old, request);
            return RunAsync("LOOKUP", request.Caller, async principal =>
            {
                if (WardenNfsSourceId.TryParse(request.DirectorySourcePath, out WardenNfsSourceId id) && id.IsPseudo)
                    return new NfsLookupPathResponse(await LookupPseudoAsync(principal, request.Caller, request.EntryName, request.CancellationToken).ConfigureAwait(false));
                WardenNfsTarget directory = await ResolveDirectoryAsync(request.DirectorySourcePath, principal, request.Caller, "LOOKUP", request.CancellationToken).ConfigureAwait(false);
                Require(directory, _PermissionExecute);
                FileObject? child = await LookupAsync(directory, request.EntryName, request.CancellationToken).ConfigureAwait(false);
                if (child == null) return new NfsLookupPathResponse(await SnapshotDirectoryAsync(directory, request.EntryName, request.Caller, request.CancellationToken).ConfigureAwait(false) ?? Missing(_AbsentId));
                return new NfsLookupPathResponse(InfoOf(directory.Container, child));
            });
        }

        /// <summary>
        /// A whole folder (READDIR without paging; <c>Object:Read</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The entries.</returns>
        public Task<NfsReadDirectoryResponse> ReadDirectoryAsync(NfsReadDirectoryRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.DirectorySourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotDirectoryEntriesAsync(old, request);
            return RunAsync("READDIR", request.Caller, async principal =>
            {
                List<NfsDirectoryEntryInfo> entries = new List<NfsDirectoryEntryInfo>();
                if (WardenNfsSourceId.TryParse(request.DirectorySourcePath, out WardenNfsSourceId id) && id.IsPseudo)
                {
                    SortedDictionary<string, FrontendContainer> visible = await VisibleAsync(principal, request.Caller, request.CancellationToken).ConfigureAwait(false);
                    foreach (KeyValuePair<string, FrontendContainer> pair in visible)
                    {
                        NfsPathInfo info = await ContainerRootInfoAsync(pair.Value, request.CancellationToken).ConfigureAwait(false);
                        if (info.Exists) entries.Add(new NfsDirectoryEntryInfo(pair.Key, info));
                    }

                    return new NfsReadDirectoryResponse(entries);
                }

                WardenNfsTarget directory = await ResolveDirectoryAsync(request.DirectorySourcePath, principal, request.Caller, "READDIR", request.CancellationToken).ConfigureAwait(false);
                Require(directory, _PermissionRead);
                string? continuation = null;
                while (true)
                {
                    long started = _Objects.Begin(directory.Container.Id, directory.Container.BackendName);
                    EnumerationResult<FileEntry> page = await _Node.ListAsync(directory.Container.BackendName, directory.Object.ObjectId, continuation, _MaxDirectoryBatch, request.CancellationToken).ConfigureAwait(false);
                    foreach (FileEntry entry in page.Objects)
                    {
                        FileObject obj = ObjectOf(entry);
                        Remember(directory.Container, obj, started);
                        entries.Add(new NfsDirectoryEntryInfo(entry.Name, InfoOf(directory.Container, obj)));
                    }

                    if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken) || page.Objects.Count == 0) break;
                    continuation = page.ContinuationToken;
                }

                return new NfsReadDirectoryResponse(entries);
            });
        }

        /// <summary>
        /// One page of a folder (READDIR, READDIRPLUS; <c>Object:Read</c>). Cookies stand for positions after the node's
        /// continuation tokens; they and the cookie verifier are valid on this replica until it restarts.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The page.</returns>
        public Task<NfsReadDirectoryPageResponse> ReadDirectoryPageAsync(NfsReadDirectoryPageRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.DirectorySourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotPageAsync(old, request.Cookie, request.MaximumEntryCount, request.Caller, request.CancellationToken);
            return RunAsync("READDIR", request.Caller, async principal =>
            {
                if (WardenNfsSourceId.TryParse(request.DirectorySourcePath, out WardenNfsSourceId id) && id.IsPseudo)
                    return await ReadPseudoPageAsync(principal, request).ConfigureAwait(false);
                WardenNfsTarget directory = await ResolveDirectoryAsync(request.DirectorySourcePath, principal, request.Caller, "READDIR", request.CancellationToken).ConfigureAwait(false);
                Require(directory, _PermissionRead);
                ulong verifier = (ulong)_BootUtc.Ticks;
                string? continuation = null;
                string backend = directory.Container.BackendName;
                long folderId = directory.Object.ObjectId;
                if (request.Cookie != 0)
                {
                    if (request.CookieVerifier != 0 && request.CookieVerifier != verifier) return NfsReadDirectoryPageResponse.StaleCookieVerifier();
                    if (!_Cookies.TryGetValue(request.Cookie, out WardenNfsCookie? cookie) || !String.Equals(cookie.DirectoryId, request.DirectorySourcePath, StringComparison.Ordinal))
                        return NfsReadDirectoryPageResponse.InvalidCookie();
                    continuation = cookie.BaseToken;
                    if (cookie.Count > 0)
                    {
                        // The cookie is inside a node page: read up to it once to learn the token after it.
                        EnumerationResult<FileEntry> skipped = await _Node.ListAsync(backend, folderId, continuation, cookie.Count, request.CancellationToken).ConfigureAwait(false);
                        if (skipped.EndOfResults || String.IsNullOrEmpty(skipped.ContinuationToken))
                            return new NfsReadDirectoryPageResponse(new List<NfsDirectoryPageEntry>(), true, verifier);
                        continuation = skipped.ContinuationToken;
                    }
                }

                int max = Math.Clamp(request.MaximumEntryCount, 1, _MaxDirectoryBatch);
                long started = _Objects.Begin(directory.Container.Id, backend);
                EnumerationResult<FileEntry> page = await _Node.ListAsync(backend, folderId, continuation, max, request.CancellationToken).ConfigureAwait(false);
                List<NfsDirectoryPageEntry> entries = new List<NfsDirectoryPageEntry>();
                for (int index = 0; index < page.Objects.Count; index++)
                {
                    FileEntry entry = page.Objects[index];
                    FileObject obj = ObjectOf(entry);
                    Remember(directory.Container, obj, started);
                    bool last = index == page.Objects.Count - 1 && !String.IsNullOrEmpty(page.ContinuationToken);
                    ulong cookie = last ? NewCookie(request.DirectorySourcePath, page.ContinuationToken, 0) : NewCookie(request.DirectorySourcePath, continuation, index + 1);
                    entries.Add(new NfsDirectoryPageEntry(entry.Name, InfoOf(directory.Container, obj), cookie));
                }

                return new NfsReadDirectoryPageResponse(entries, page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken), verifier);
            });
        }

        /// <summary>
        /// Read a range of a file (READ; <c>Object:Read</c>). A structured value is not readable as bytes.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The bytes.</returns>
        public Task<NfsReadFileResponse> ReadFileAsync(NfsReadFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotReadAsync(old, request);
            return RunAsync("READ", request.Caller, async principal =>
            {
                WardenNfsTarget? target = await TryResolveAsync(request.SourcePath, principal, request.Caller, "READ", null, request.CancellationToken).ConfigureAwait(false);
                if (target == null || target.Object.Kind == FileKindEnum.Directory || target.Object.Kind == FileKindEnum.Symlink) return new NfsReadFileResponse(Array.Empty<byte>(), true, false);
                if (target.Object.Kind == FileKindEnum.StructuredValue) throw new IOException("'" + target.Object.Path + "' is a structured value; read it over RESP or the value routes.");
                RequireData(target, _PermissionRead);
                if (request.Offset > long.MaxValue) return new NfsReadFileResponse(Array.Empty<byte>(), true);
                int count = (int)Math.Min(request.Count, (uint)_Settings().MaxIoBytes);
                NfsNodeRead read = await _Node.ReadAsync(target.Container.BackendName, target.Object.ObjectId, (long)request.Offset, count, request.CancellationToken).ConfigureAwait(false);
                return new NfsReadFileResponse(read.Data, read.Eof);
            });
        }

        /// <summary>
        /// A symbolic link's target (READLINK; <c>Object:Read</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The link and its target.</returns>
        public Task<NfsReadSymbolicLinkResponse> ReadSymbolicLinkAsync(NfsReadSymbolicLinkRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotReadLinkAsync(old, request);
            return RunAsync("READLINK", request.Caller, async principal =>
            {
                WardenNfsTarget? target = await TryResolveAsync(request.SourcePath, principal, request.Caller, "READLINK", null, request.CancellationToken).ConfigureAwait(false);
                if (target == null) return new NfsReadSymbolicLinkResponse(Missing(request.SourcePath), String.Empty);
                NfsPathInfo info = InfoOf(target.Container, target.Object);
                if (target.Object.Kind != FileKindEnum.Symlink) return new NfsReadSymbolicLinkResponse(info, String.Empty);
                FileObject link = target.Object;
                if (link.SymlinkTarget == null) link = await ObjectAsync(target.Container, target.ObjectId, true, request.CancellationToken).ConfigureAwait(false) ?? link;
                return new NfsReadSymbolicLinkResponse(info, link.SymlinkTarget ?? String.Empty);
            });
        }

        /// <summary>
        /// The folder an object is in (LOOKUPP, <c>..</c>; <c>Object:Read</c>): a container's root has the pseudo root as its
        /// parent when reached through it, and none in its own export.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The parent, or null.</returns>
        public Task<NfsGetParentResponse> GetParentAsync(NfsGetParentRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId old)) return SnapshotParentAsync(old, request);
            return RunAsync("LOOKUPP", request.Caller, async principal =>
            {
                if (!WardenNfsSourceId.TryParse(request.SourcePath, out WardenNfsSourceId id) || id.IsPseudo) return new NfsGetParentResponse(null);
                bool viaPseudo = String.Equals(request.ExportPath, PseudoRootExportPath, StringComparison.Ordinal);
                WardenNfsTarget? target = await TryResolveAsync(request.SourcePath, principal, request.Caller, "LOOKUPP", null, request.CancellationToken).ConfigureAwait(false);
                if (target == null) return new NfsGetParentResponse(null);
                if (target.ObjectId == 0) return new NfsGetParentResponse(viaPseudo ? PseudoInfo() : null);
                string parentPath = ParentOf(target.Object.Path);
                FileObject? parent;
                if (parentPath.Length == 0)
                {
                    parent = await ObjectAsync(target.Container, 0, false, request.CancellationToken).ConfigureAwait(false);
                }
                else
                {
                    long started = _Objects.Begin(target.Container.Id, target.Container.BackendName);
                    FileResolution? resolved = await _Node.ResolveAsync(target.Container.BackendName, parentPath, request.CancellationToken).ConfigureAwait(false);
                    parent = resolved?.Object;
                    if (parent != null) Remember(target.Container, parent, started);
                }

                return new NfsGetParentResponse(parent != null ? InfoOf(target.Container, parent) : null);
            });
        }

        /// <summary>
        /// Whether an object belongs to an export: every object belongs to the pseudo root's export, and to its own
        /// container's export.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The answer.</returns>
        public Task<NfsCheckExportMembershipResponse> CheckExportMembershipAsync(NfsCheckExportMembershipRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId old))
            {
                bool below = WardenNfsSourceId.TryParse(request.ExportSourcePath, out WardenNfsSourceId of) && (of.IsPseudo || WardenNfsSnapshotSourceId.KeyOf(of.ContainerId) == old.ContainerKey);
                return Task.FromResult(new NfsCheckExportMembershipResponse(below));
            }

            if (!WardenNfsSourceId.TryParse(request.ExportSourcePath, out WardenNfsSourceId export) || !WardenNfsSourceId.TryParse(request.SourcePath, out WardenNfsSourceId member))
                return Task.FromResult(new NfsCheckExportMembershipResponse(false));
            if (export.IsPseudo) return Task.FromResult(new NfsCheckExportMembershipResponse(true));
            bool same = !member.IsPseudo && String.Equals(export.ContainerId, member.ContainerId, StringComparison.Ordinal);
            return Task.FromResult(new NfsCheckExportMembershipResponse(same));
        }

        /// <summary>
        /// An open of an object begins; nothing is held for it.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Acknowledged.</returns>
        public Task<NfsObjectReferenceResponse> RetainObjectAsync(NfsObjectReferenceRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Task.FromResult(NfsObjectReferenceResponse.Acknowledged);
        }

        /// <summary>
        /// The last open of an object ended: unstable writes made through this replica are committed on the node.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Acknowledged.</returns>
        public async Task<NfsObjectReferenceResponse> ReleaseObjectAsync(NfsObjectReferenceRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSourceId.TryParse(request.SourcePath, out WardenNfsSourceId id) && !id.IsPseudo && _Unstable.TryRemove(request.SourcePath, out string? backend))
            {
                try
                {
                    await _Node.CommitAsync(backend, id.ObjectId, request.CancellationToken).ConfigureAwait(false);
                    Forget(id.ContainerId, id.ObjectId);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is OutOfMemoryException))
                {
                    _Logging?.Debug(_Header + "committing " + request.SourcePath + " after its last NFS open: " + ex.Message);
                }
            }

            return NfsObjectReferenceResponse.Acknowledged;
        }

        /// <summary>
        /// An object's owner and group as numeric ids (NFSv4 <c>owner</c>, <c>owner_group</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The ids.</returns>
        public async Task<NfsGetIdentityResponse> GetIdentityAsync(NfsGetIdentityRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId old)) return await SnapshotIdentityAsync(old, request).ConfigureAwait(false);
            if (WardenNfsSourceId.TryParse(request.SourcePath, out WardenNfsSourceId id) && id.IsPseudo) return new NfsGetIdentityResponse("0", "0");
            if (_Owners.TryGetValue(request.SourcePath, out WardenNfsOwner? cached) && Environment.TickCount64 - cached.ReadMs < _OwnerCacheMs)
                return new NfsGetIdentityResponse(cached.Uid.ToString(CultureInfo.InvariantCulture), cached.Gid.ToString(CultureInfo.InvariantCulture));
            return await RunAsync("GETOWNER", request.Caller, async principal =>
            {
                WardenNfsTarget target = await ResolveAsync(request.SourcePath, principal, request.Caller, "GETOWNER", request.CancellationToken).ConfigureAwait(false);
                long uid = target.Object.FileAttributes?.Uid ?? 0;
                long gid = target.Object.FileAttributes?.Gid ?? 0;
                return new NfsGetIdentityResponse(uid.ToString(CultureInfo.InvariantCulture), gid.ToString(CultureInfo.InvariantCulture));
            }).ConfigureAwait(false);
        }

        private async Task<NfsPathInfo> LookupPseudoAsync(WardenNfsPrincipal principal, NfsCallerContext? caller, string name, CancellationToken token)
        {
            if (!IsName(name)) return Missing(_AbsentId);
            SortedDictionary<string, FrontendContainer> visible = await VisibleAsync(principal, caller, token).ConfigureAwait(false);
            if (!visible.TryGetValue(name, out FrontendContainer? container)) return Missing(_AbsentId);
            return await ContainerRootInfoAsync(container, token).ConfigureAwait(false);
        }

        private async Task<NfsPathInfo> ContainerRootInfoAsync(FrontendContainer container, CancellationToken token)
        {
            FileObject? root = await ObjectAsync(container, 0, false, token).ConfigureAwait(false);
            return root != null ? InfoOf(container, root) : Missing(_AbsentId);
        }

        private async Task<NfsReadDirectoryPageResponse> ReadPseudoPageAsync(WardenNfsPrincipal principal, NfsReadDirectoryPageRequest request)
        {
            SortedDictionary<string, FrontendContainer> visible = await VisibleAsync(principal, request.Caller, request.CancellationToken).ConfigureAwait(false);
            List<string> names = new List<string>(visible.Keys);
            ulong verifier = (ulong)String.Join("/", names).GetHashCode() ^ (ulong)_BootUtc.Ticks;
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
                NfsPathInfo info = await ContainerRootInfoAsync(visible[names[index]], request.CancellationToken).ConfigureAwait(false);
                if (!info.Exists) continue;
                entries.Add(new NfsDirectoryPageEntry(names[index], info, NfsDirectoryPageEntry.MinimumCookie + (ulong)index));
            }

            return new NfsReadDirectoryPageResponse(entries, index >= names.Count, verifier);
        }

        // A name in a folder by path: the folder's path from the node (cached), then the child's. A folder's cached path
        // can be stale after another client moved it; a miss or a child of another parent reads the folder again.
        private async Task<FileObject?> LookupAsync(WardenNfsTarget directory, string name, CancellationToken token)
        {
            if (!IsName(name)) return null;
            FileObject folder = directory.Object;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                long started = _Objects.Begin(directory.Container.Id, directory.Container.BackendName);
                FileResolution? resolved = await _Node.ResolveAsync(directory.Container.BackendName, Join(folder.Path, name), token).ConfigureAwait(false);
                if (resolved != null && resolved.ParentId == folder.ObjectId)
                {
                    Remember(directory.Container, resolved.Object, started);
                    return resolved.Object;
                }

                if (attempt > 0) break;
                FileObject? current = await ObjectAsync(directory.Container, directory.ObjectId, true, token).ConfigureAwait(false);
                if (current == null) throw new FileNotFoundException("The folder no longer exists.");
                if (String.Equals(current.Path, folder.Path, StringComparison.Ordinal) && resolved == null) break;
                folder = current;
            }

            return null;
        }

        private ulong NewCookie(string directoryId, string? baseToken, int count)
        {
            ulong cookie = (ulong)Interlocked.Increment(ref _NextCookie);
            _Cookies[cookie] = new WardenNfsCookie(directoryId, baseToken, count);
            _CookieOrder.Enqueue(cookie);
            while (_CookieOrder.Count > _MaxCookies && _CookieOrder.TryDequeue(out ulong oldest)) _Cookies.TryRemove(oldest, out _);
            return cookie;
        }

        // Data access: the owner may always read and write what it reached (as knfsd's owner override); others need the bits.
        private void RequireData(WardenNfsTarget target, int want)
        {
            if (!EnforceModeBits) return;
            long uid = target.Object.FileAttributes?.Uid ?? 0;
            if (target.Principal.Uid == uid) return;
            Require(target, want);
        }
    }
}
