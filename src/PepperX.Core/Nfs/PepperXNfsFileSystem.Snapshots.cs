namespace PepperX.Core.Nfs
{
    using System;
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
    using PepperX.Core.Services;

    /// <summary>
    /// Snapshots under <c>.snapshot</c> (archive/FILE_PROTOCOLS_PLAN.md FP25). Every live folder has one: it is not listed, but opens by
    /// name, and holds a read-only folder per snapshot that has the live folder. Whatever is reached through it is admitted by the
    /// live folder's export, for the caller the export makes of the client, and then by the mode and owner the snapshot recorded.
    /// </summary>
    public sealed partial class PepperXNfsFileSystem
    {
        #region Public-Members

        /// <summary>
        /// Name of the folder that lists the snapshots of the folder it is in.
        /// </summary>
        public const string SnapshotDirectoryName = ".snapshot";

        /// <summary>
        /// Scheme of the identity of files and folders of snapshots. State under it names no live object.
        /// </summary>
        public const string SnapshotIdentityScheme = "pepperx-snapshot";

        #endregion

        #region Private-Members

        private const ulong _SnapshotCookieMark = 1UL << 62;
        private const int _SnapshotListMode = 365;
        private const string _SnapshotReadOnly = "A snapshot is read-only.";

        #endregion

        #region Private-Methods

        // The snapshots, when this node serves them over NFS.
        private SnapshotTreeService? SnapshotTree
        {
            get
            {
                return _Settings.Nfs.SnapshotDirectory ? _Files.SnapshotTree : null;
            }
        }

        // While folders have a .snapshot, no client may make a real one that would hide it. One made by another protocol does.
        private void RequireNameAllowed(string name)
        {
            if (SnapshotTree != null && String.Equals(name, SnapshotDirectoryName, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("'" + SnapshotDirectoryName + "' is the folder of the snapshots here; no other may have the name.");
        }

        // The live folder an identifier was reached through, for a caller its export admits; null when it is gone.
        private async Task<NfsTarget?> SnapshotFolderAsync(NfsSnapshotSourceId id, NfsCallerContext? caller, CancellationToken token)
        {
            if (SnapshotTree == null) return null;
            NfsTarget? live = await TryResolveAsync(id.FolderSourceId, caller, token).ConfigureAwait(false);
            return live != null && live.Record.Entry.Kind == FsEntryKindEnum.Directory ? live : null;
        }

        private static async Task<SnapshotFolder?> SnapshotOfAsync(SnapshotTreeService tree, NfsTarget live, Func<Snapshot, bool> match, CancellationToken token)
        {
            foreach (SnapshotFolder folder in await tree.FoldersAsync(live.Served.Container.Id, live.ObjectId, token).ConfigureAwait(false))
            {
                if (match(folder.Snapshot)) return folder;
            }
            return null;
        }

        // The file or folder of a snapshot an identifier names, or null when stale: the live folder, the snapshot, or an object of
        // it that expired is gone.
        private async Task<NfsSnapshotTarget?> TryResolveSnapshotAsync(NfsSnapshotSourceId id, NfsCallerContext? caller, CancellationToken token)
        {
            NfsTarget? live = await SnapshotFolderAsync(id, caller, token).ConfigureAwait(false);
            SnapshotTreeService? tree = SnapshotTree;
            if (live == null || tree == null || id.IsList) return null;
            SnapshotFolder? folder = await SnapshotOfAsync(tree, live, snapshot => String.Equals(snapshot.Id, id.SnapshotId, StringComparison.Ordinal), token).ConfigureAwait(false);
            if (folder == null) return null;
            SnapshotTreeNode? node = await tree.ReadAsync(folder.Snapshot, id.NodeId, token).ConfigureAwait(false);
            if (node == null || !IsUnder(node.Path, folder.Path)) return null;
            return new NfsSnapshotTarget(live, folder, node);
        }

        private async Task<NfsSnapshotTarget> ResolveSnapshotAsync(NfsSnapshotSourceId id, NfsCallerContext? caller, CancellationToken token)
        {
            return await TryResolveSnapshotAsync(id, caller, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The snapshot, or the folder it was reached through, no longer exists.", id.ToString());
        }

        private static bool IsUnder(string path, string folder)
        {
            return folder.Length == 0 || String.Equals(path, folder, StringComparison.Ordinal) || path.StartsWith(folder + "/", StringComparison.Ordinal);
        }

        private PosixAttributes PosixOf(NfsSnapshotTarget target)
        {
            return _Files.SnapshotTree!.PosixOf(target.Live.Served.Container, target.Folder.Snapshot, target.Node);
        }

        private void Require(NfsSnapshotTarget target, int want)
        {
            if (!EnforceModeBits) return;
            PosixAttributes posix = PosixOf(target);
            if (!NfsPermissions.Allows(target.Live.Who, posix.Uid, posix.Gid, posix.Mode, want, target.Node.Kind == FsEntryKindEnum.Directory))
                throw new UnauthorizedAccessException("Permission denied.");
        }

        // As RequireData: an owner reads what is its own, and who may run a file may read it.
        private void RequireSnapshotData(NfsSnapshotTarget target)
        {
            if (!EnforceModeBits) return;
            PosixAttributes posix = PosixOf(target);
            NfsCallerIdentity who = target.Live.Who;
            if (who.Uid == posix.Uid) return;
            if (NfsPermissions.Allows(who, posix.Uid, posix.Gid, posix.Mode, NfsPermissions.Read, false)) return;
            if (NfsPermissions.Allows(who, posix.Uid, posix.Gid, posix.Mode, NfsPermissions.Execute, false)) return;
            throw new UnauthorizedAccessException("Permission denied.");
        }

        /// <summary>
        /// Identity of a file of a snapshot, under which its opens and locks are kept: apart from those of the live file, and the same
        /// on every node and for the file servers outside the cluster.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="stateName">Name of the file (<see cref="SnapshotTreeNode.StateNameOf(ulong, string)"/>).</param>
        /// <returns>The identity.</returns>
        internal static NfsFileHandleIdentity SnapshotIdentityOf(string containerId, string stateName)
        {
            return new NfsFileHandleIdentity(SnapshotIdentityScheme, containerId + "/" + stateName);
        }

        private NfsPathInfo SnapshotInfo(NfsSnapshotTarget target)
        {
            SnapshotTreeNode node = target.Node;
            Snapshot snapshot = target.Folder.Snapshot;
            PosixAttributes posix = PosixOf(target);
            NfsPathKind kind = node.Kind == FsEntryKindEnum.Directory ? NfsPathKind.Directory : node.Kind == FsEntryKindEnum.Symlink ? NfsPathKind.SymbolicLink : NfsPathKind.File;
            ulong fileId = SnapshotTreeNode.FileIdOf(snapshot.Id, node.ObjectId, node.Path);
            return new NfsPathInfo(
                new NfsSnapshotSourceId(target.Live.Served.Export.Id, target.Live.ObjectId, snapshot.Id, node.NodeId).ToString(),
                kind,
                kind == NfsPathKind.Directory ? (ulong)_DirectorySizeBytes : (ulong)node.SizeBytes,
                new DateTimeOffset(DateTime.SpecifyKind(posix.AccessedUtc!.Value, DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(posix.ModifiedUtc!.Value, DateTimeKind.Utc)),
                new DateTimeOffset(DateTime.SpecifyKind(posix.ChangedUtc!.Value, DateTimeKind.Utc)),
                (uint)(posix.Mode & NfsPermissions.ModeMask),
                SnapshotIdentityOf(target.Live.Served.Container.Id, SnapshotTreeNode.StateNameOf(NfsFileHandleCodec.KeyOf(snapshot.Id), node.NodeId)))
            {
                LinkCount = (uint)posix.LinkCount,
                FileId = fileId,
                Uid = (uint)posix.Uid,
                Gid = (uint)posix.Gid
            };
        }

        // The folder that lists the snapshots of a live folder.
        private async Task<NfsPathInfo> SnapshotListInfoAsync(SnapshotTreeService tree, NfsTarget live, CancellationToken token)
        {
            Container container = live.Served.Container;
            DateTime changed = container.CreatedUtc;
            ulong set = 0;
            foreach (SnapshotFolder folder in await tree.FoldersAsync(container.Id, live.ObjectId, token).ConfigureAwait(false))
            {
                set ^= NfsFileHandleCodec.KeyOf(folder.Snapshot.Id);
                if (folder.Snapshot.AsOfUtc!.Value > changed) changed = folder.Snapshot.AsOfUtc.Value;
            }
            // Clients read a folder again when its time moves. The time is that of the newest snapshot; what is below a millisecond
            // stands for which snapshots there are, so that it moves as well when one is deleted.
            changed = changed.AddTicks(-(changed.Ticks % TimeSpan.TicksPerMillisecond) + (long)(set % (ulong)TimeSpan.TicksPerMillisecond));
            DateTimeOffset time = new DateTimeOffset(DateTime.SpecifyKind(changed, DateTimeKind.Utc));
            ulong fileId = SnapshotTreeNode.ListFileIdOf(container.Id, live.ObjectId);
            return new NfsPathInfo(
                new NfsSnapshotSourceId(live.Served.Export.Id, live.ObjectId).ToString(),
                NfsPathKind.Directory,
                (ulong)_DirectorySizeBytes,
                time,
                time,
                time,
                (uint)_SnapshotListMode,
                new NfsFileHandleIdentity(SnapshotIdentityScheme, "list/" + fileId.ToString("x16", CultureInfo.InvariantCulture)))
            {
                LinkCount = (uint)_DirectoryLinks,
                FileId = fileId
            };
        }

        private async Task<NfsPathInfo> SnapshotPathInfoAsync(NfsSnapshotSourceId id, NfsCallerContext? caller, NfsRequestScope scope, CancellationToken token)
        {
            if (id.IsList)
            {
                NfsTarget? live = await SnapshotFolderAsync(id, caller, token).ConfigureAwait(false);
                SnapshotTreeService? tree = SnapshotTree;
                if (live == null || tree == null) return Missing(id.ToString());
                scope.Container = live.Served.Container.Name;
                return await SnapshotListInfoAsync(tree, live, token).ConfigureAwait(false);
            }
            NfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, caller, token).ConfigureAwait(false);
            if (target == null) return Missing(id.ToString());
            scope.Container = target.Live.Served.Container.Name;
            return SnapshotInfo(target);
        }

        // The live folder and its snapshots, or a refusal that the folder is gone.
        private async Task<NfsTarget> RequireSnapshotListAsync(NfsSnapshotSourceId id, NfsCallerContext? caller, NfsRequestScope scope, CancellationToken token)
        {
            NfsTarget live = await SnapshotFolderAsync(id, caller, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The folder whose snapshots these are no longer exists.", id.ToString());
            scope.Container = live.Served.Container.Name;
            return live;
        }

        private async Task<NfsSnapshotTarget> RequireSnapshotDirectoryAsync(NfsSnapshotSourceId id, NfsCallerContext? caller, NfsRequestScope scope, int want, CancellationToken token)
        {
            NfsSnapshotTarget target = await ResolveSnapshotAsync(id, caller, token).ConfigureAwait(false);
            scope.Container = target.Live.Served.Container.Name;
            if (target.Node.Kind != FsEntryKindEnum.Directory) throw new DirectoryNotFoundException("The object is not a folder.");
            Require(target, want);
            return target;
        }

        // The top folder of a snapshot, or null when the snapshot has it no more.
        private static async Task<NfsSnapshotTarget?> SnapshotTopAsync(SnapshotTreeService tree, NfsTarget live, SnapshotFolder folder, CancellationToken token)
        {
            SnapshotTreeNode? top = await tree.LookupAsync(live.Served.Container, folder.Snapshot, folder.Path, token).ConfigureAwait(false);
            return top == null || top.Kind != FsEntryKindEnum.Directory ? null : new NfsSnapshotTarget(live, folder, top);
        }

        private async Task<NfsPathInfo> SnapshotLookupAsync(NfsSnapshotSourceId id, string name, NfsCallerContext? caller, NfsRequestScope scope, CancellationToken token)
        {
            if (id.IsList)
            {
                NfsTarget live = await RequireSnapshotListAsync(id, caller, scope, token).ConfigureAwait(false);
                SnapshotTreeService tree = _Files.SnapshotTree!;
                SnapshotFolder? folder = await SnapshotOfAsync(tree, live, snapshot => String.Equals(snapshot.Name, name, StringComparison.Ordinal), token).ConfigureAwait(false);
                NfsSnapshotTarget? top = folder == null ? null : await SnapshotTopAsync(tree, live, folder, token).ConfigureAwait(false);
                return top == null ? Missing(_AbsentId) : SnapshotInfo(top);
            }
            NfsSnapshotTarget directory = await RequireSnapshotDirectoryAsync(id, caller, scope, NfsPermissions.Execute, token).ConfigureAwait(false);
            SnapshotTreeNode? child = await _Files.SnapshotTree!.ChildAsync(directory.Live.Served.Container, directory.Folder.Snapshot, directory.Node, name, token).ConfigureAwait(false);
            return child == null ? Missing(_AbsentId) : SnapshotInfo(directory.With(child));
        }

        // A page of a folder under .snapshot. Its cookies come from what the entries are, not from this node: a client may go on on
        // another node, or after a restart.
        private async Task<NfsReadDirectoryPageResponse> SnapshotPageAsync(NfsSnapshotSourceId id, ulong cookie, int maximum, NfsCallerContext? caller, NfsRequestScope scope, CancellationToken token)
        {
            int max = Math.Clamp(maximum, 1, _MaxDirectoryBatch);
            List<NfsDirectoryPageEntry> entries = new List<NfsDirectoryPageEntry>();
            if (id.IsList)
            {
                NfsTarget live = await RequireSnapshotListAsync(id, caller, scope, token).ConfigureAwait(false);
                SnapshotTreeService tree = _Files.SnapshotTree!;
                // In the order of their cookies, so that a listing goes on where it was although a snapshot was deleted meanwhile.
                SortedDictionary<ulong, SnapshotFolder> ordered = new SortedDictionary<ulong, SnapshotFolder>();
                foreach (SnapshotFolder folder in await tree.FoldersAsync(live.Served.Container.Id, live.ObjectId, token).ConfigureAwait(false))
                    ordered.TryAdd(SnapshotListCookie(folder.Snapshot.Id), folder);
                foreach (KeyValuePair<ulong, SnapshotFolder> pair in ordered)
                {
                    if (pair.Key <= cookie) continue;
                    if (entries.Count == max) return new NfsReadDirectoryPageResponse(entries, false, 0UL);
                    NfsSnapshotTarget? top = await SnapshotTopAsync(tree, live, pair.Value, token).ConfigureAwait(false);
                    if (top != null) entries.Add(new NfsDirectoryPageEntry(pair.Value.Snapshot.Name, SnapshotInfo(top), pair.Key));
                }
                return new NfsReadDirectoryPageResponse(entries, true, 0UL);
            }
            NfsSnapshotTarget directory = await RequireSnapshotDirectoryAsync(id, caller, scope, NfsPermissions.Read, token).ConfigureAwait(false);
            SnapshotTreePage? page = await _Files.SnapshotTree!.ListAfterCookieAsync(directory.Folder.Snapshot, directory.Node, cookie, max, token).ConfigureAwait(false);
            if (page == null) return NfsReadDirectoryPageResponse.InvalidCookie();
            foreach (SnapshotTreeNode node in page.Nodes)
                entries.Add(new NfsDirectoryPageEntry(node.Name, SnapshotInfo(directory.With(node)), SnapshotTreeService.CookieOf(node.NodeId)));
            return new NfsReadDirectoryPageResponse(entries, !page.More, 0UL);
        }

        private static ulong SnapshotListCookie(string snapshotId)
        {
            return (NfsFileHandleCodec.KeyOf(snapshotId) >> 2) | _SnapshotCookieMark;
        }

        private async Task<NfsReadFileResponse> SnapshotReadAsync(NfsSnapshotSourceId id, NfsReadFileRequest request, NfsRequestScope scope)
        {
            NfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, request.Caller, request.CancellationToken).ConfigureAwait(false);
            if (target == null || target.Node.Kind == FsEntryKindEnum.Directory) return new NfsReadFileResponse(Array.Empty<byte>(), true, false);
            scope.Container = target.Live.Served.Container.Name;
            RequireSnapshotData(target);
            if (target.Node.Kind == FsEntryKindEnum.Structured)
                throw new IOException("'" + target.Node.Path + "' is a structured value; read it over RESP or the snapshot routes.");
            if (target.Node.Kind != FsEntryKindEnum.File || request.Offset > long.MaxValue) return new NfsReadFileResponse(Array.Empty<byte>(), true);
            int count = (int)Math.Min(request.Count, (uint)_Settings.Nfs.MaxIoBytes);
            FileReadResult read = await _Files.SnapshotTree!.ReadDataAsync(target.Folder.Snapshot, target.Node, (long)request.Offset, count, request.CancellationToken).ConfigureAwait(false);
            scope.BytesOut = read.Data.Length;
            return new NfsReadFileResponse(read.Data, read.Eof);
        }

        private async Task<NfsReadSymbolicLinkResponse> SnapshotReadLinkAsync(NfsSnapshotSourceId id, NfsReadSymbolicLinkRequest request, NfsRequestScope scope)
        {
            NfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, request.Caller, request.CancellationToken).ConfigureAwait(false);
            if (target == null) return new NfsReadSymbolicLinkResponse(Missing(request.SourcePath), String.Empty);
            scope.Container = target.Live.Served.Container.Name;
            string link = await _Files.SnapshotTree!.ReadLinkAsync(target.Folder.Snapshot, target.Node, request.CancellationToken).ConfigureAwait(false);
            return new NfsReadSymbolicLinkResponse(SnapshotInfo(target), link);
        }

        private async Task<NfsGetParentResponse> SnapshotParentAsync(NfsSnapshotSourceId id, NfsGetParentRequest request, NfsRequestScope scope)
        {
            if (id.IsList)
            {
                NfsTarget? live = await SnapshotFolderAsync(id, request.Caller, request.CancellationToken).ConfigureAwait(false);
                if (live == null) return new NfsGetParentResponse(null);
                scope.Container = live.Served.Container.Name;
                return new NfsGetParentResponse(await InfoOfAsync(live, request.CancellationToken).ConfigureAwait(false));
            }
            NfsSnapshotTarget? target = await TryResolveSnapshotAsync(id, request.Caller, request.CancellationToken).ConfigureAwait(false);
            if (target == null) return new NfsGetParentResponse(null);
            scope.Container = target.Live.Served.Container.Name;
            SnapshotTreeService tree = _Files.SnapshotTree!;
            if (target.IsTop) return new NfsGetParentResponse(await SnapshotListInfoAsync(tree, target.Live, request.CancellationToken).ConfigureAwait(false));
            SnapshotTreeNode? parent = await tree.LookupAsync(target.Live.Served.Container, target.Folder.Snapshot, ParentOf(target.Node.Path), request.CancellationToken).ConfigureAwait(false);
            return new NfsGetParentResponse(parent == null ? null : SnapshotInfo(target.With(parent)));
        }

        private async Task<NfsGetIdentityResponse> SnapshotIdentityAsync(NfsSnapshotSourceId id, CancellationToken token)
        {
            if (id.IsList) return new NfsGetIdentityResponse("0", "0");
            PosixAttributes posix = PosixOf(await ResolveSnapshotAsync(id, null, token).ConfigureAwait(false));
            return new NfsGetIdentityResponse(posix.Uid.ToString(CultureInfo.InvariantCulture), posix.Gid.ToString(CultureInfo.InvariantCulture));
        }

        private async Task<NfsResolveFileHandleResponse> ResolveSnapshotHandleAsync(NfsSnapshotHandle handle, CancellationToken token)
        {
            NfsResolveFileHandleResponse stale = new NfsResolveFileHandleResponse(new NfsFileHandleResolution(false));
            NfsExportSnapshot exports = await SnapshotAsync(token).ConfigureAwait(false);
            NfsServedExport? served = exports.ByKey(handle.ExportKey);
            SnapshotTreeService? tree = SnapshotTree;
            if (served == null || tree == null) return stale;
            if (handle.IsList)
                return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(true, new NfsFileHandleTarget(served.ExportPath, new NfsSnapshotSourceId(served.Export.Id, handle.FolderId).ToString())));
            foreach (SnapshotFolder folder in await tree.FoldersAsync(served.Container.Id, handle.FolderId, token).ConfigureAwait(false))
            {
                if (NfsFileHandleCodec.KeyOf(folder.Snapshot.Id) != handle.SnapshotKey) continue;
                string source = new NfsSnapshotSourceId(served.Export.Id, handle.FolderId, folder.Snapshot.Id, handle.NodeId).ToString();
                SnapshotTreeNode? node = await tree.ReadAsync(folder.Snapshot, handle.NodeId, token).ConfigureAwait(false);
                if (node == null) return stale;
                NfsFileHandleIdentity identity = SnapshotIdentityOf(served.Container.Id, SnapshotTreeNode.StateNameOf(handle.SnapshotKey, node.NodeId));
                return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(true, new NfsFileHandleTarget(served.ExportPath, source, identity)));
            }
            return stale;
        }

        #endregion
    }
}
