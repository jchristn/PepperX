namespace Test.Shared.Suites
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Client;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Smb;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Snapshots for file clients on a node (archive/FILE_PROTOCOLS_PLAN.md FP25): <c>.snapshot</c> over NFS and previous versions over SMB.
    /// The Linux kernel and smbclient checks are in tests/files/snapshots.
    /// </summary>
    public static class SnapshotFilesSuite
    {
        #region Private-Members

        private const string _SuiteId = "SnapshotFiles";
        private const string _User = "alice";
        private const string _Password = "correct-horse-battery";
        private const string _Loopback = "127.0.0.1";
        private const uint _Owner = 1000;
        private const uint _Other = 2000;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_SuiteId, "Snapshots over NFS and SMB on a node (FP25)", new List<TestCaseDescriptor>
            {
                Case("Browse", "NFS: .snapshot is not listed, opens by name in every folder, and holds the files as they were", BrowseAsync),
                Case("ReadOnly", "NFS: every write under .snapshot is refused, and so is making a .snapshot", ReadOnlyAsync),
                Case("RealFolder", "NFS: a real folder named .snapshot comes first", RealFolderAsync),
                Case("Handles", "NFS: handles are stable, file IDs differ from the live ones, and a deleted or expired snapshot is stale", HandlesAsync),
                Case("Links", "NFS: hard links share a file ID, and symbolic links read as stored", LinksAsync),
                Case("ModeBits", "NFS: the recorded mode and owner decide, also after the live file changed", ModeBitsAsync),
                Case("FolderExport", "NFS: an export of a folder shows that folder's versions through a rename, never another folder's", FolderExportAsync),
                Case("LargeFolder", "NFS: a large folder of files and nested folders lists each name once", LargeFolderAsync),
                Case("Settings", "Both: the settings turn .snapshot and previous versions off and on live", SettingsAsync),
                Case("Tokens", "SMB: tokens, paths that hold one, and the state key of a version", TokensAsync),
                Case("Versions", "SMB: a path with a time lists and reads the snapshot, and restores a file", VersionsAsync),
                Case("VersionsByTime", "SMB: an open with its time in a create context (TWrp) lists and reads the snapshot, shares state with an open by path, and changes nothing", VersionsByTimeAsync),
                Case("VersionsReadOnly", "SMB: every change to a previous version is refused", VersionsReadOnlyAsync),
                Case("FolderShare", "SMB: a share of a folder shows that folder's versions through a rename, never another folder's", FolderShareAsync),
                Case("SmbState", "SMB: opens, share modes, and locks on a previous version are between its own clients, never with the live file, and leave nothing", SmbStateAsync),
                Case("NfsState", "NFS: opens, share reservations, and locks in a snapshot are between its own clients, never with the live file, and leave nothing", NfsStateAsync),
                Case("AnyCase", "Both: names in any case in a case-insensitive container", AnyCaseAsync)
            });
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task BrowseAsync(NfsNode n, CancellationToken ct)
        {
            await NfsNodeSuite.PutObjectAsync(n, "docs/deep/er/note.txt", "nested", ct);
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            Ok(await m.MakeDirectoryAsync("made", ct), "mkdir");
            await SnapshotAsync(n, "one", ct);
            await NfsNodeSuite.PutObjectAsync(n, "docs/readme.txt", "changed since", ct);
            await NfsNodeSuite.PutObjectAsync(n, "docs/new.txt", "new", ct);
            Ok(await m.RemoveDirectoryAsync("made", ct), "rmdir");
            // In Memory mode a folder that exists only because of the names under it has no ID until it is first opened.
            Ok(await m.HandleAsync("docs", ct), "open the folder");
            await SnapshotAsync(n, "two", ct);

            Check.Equal("docs", Names(await m.ListAsync(String.Empty, ct)), "the root does not list .snapshot");
            Check.Equal("deep,new.txt,readme.txt", Names(await m.ListAsync("docs", ct)), "nor does a folder");
            Check.Equal("one,two", Names(await m.ListAsync(".snapshot", ct)), "the snapshots of the root");
            Check.Equal("docs,made", Names(await m.ListAsync(".snapshot/one", ct)), "the root as it was");
            Check.Equal("docs", Names(await m.ListAsync(".snapshot/two", ct)), "the root as it was later");
            Check.Equal(String.Empty, Names(await m.ListAsync(".snapshot/one/made", ct)), "an empty folder");
            Check.Equal("deep,readme.txt", Names(await m.ListAsync(".snapshot/one/docs", ct)), "a folder as it was");
            Check.Equal("readme", await TextAsync(m, ".snapshot/one/docs/readme.txt", ct), "the old content");
            Check.Equal("changed since", await TextAsync(m, ".snapshot/two/docs/readme.txt", ct), "the later content");
            Check.Equal("nested", await TextAsync(m, ".snapshot/one/docs/deep/er/note.txt", ct), "a nested file");
            Check.Equal(OpenNfsV3Status.NoEntry, (await m.GetAttributesAsync(".snapshot/one/docs/new.txt", ct)).Status, "a file made later");
            Check.Equal(OpenNfsV3Status.NoEntry, (await m.GetAttributesAsync(".snapshot/three", ct)).Status, "no such snapshot");
            Check.Equal(OpenNfsV3Status.NoEntry, (await m.GetAttributesAsync(".snapshot/one/.snapshot", ct)).Status, "no snapshots of a snapshot");

            Check.True(Names(await m.ListAsync("docs/.snapshot", ct)).EndsWith("two", StringComparison.Ordinal), "a folder has its own .snapshot");
            Check.Equal("deep,new.txt,readme.txt", Names(await m.ListAsync("docs/.snapshot/two", ct)), "which holds the folder itself");
            Check.Equal("changed since", await TextAsync(m, "docs/.snapshot/two/readme.txt", ct), "and its files");
            if (TestTarget.Current == TestTargetEnum.Durable) Check.Equal("readme", await TextAsync(m, "docs/.snapshot/one/readme.txt", ct), "a folder nobody had opened is found too");

            NfsTestResult file = await m.GetAttributesAsync(".snapshot/one/docs/readme.txt", ct);
            Check.Equal(6UL, file.Attributes!.SizeBytes, "the old size");
        }

        private static async Task ReadOnlyAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            await SnapshotAsync(n, "one", ct);
            Refused(await m.CreateFileAsync(".snapshot/one/docs/x", ct), "create");
            Refused(await m.MakeDirectoryAsync(".snapshot/one/x", ct), "mkdir");
            Refused(await m.MakeDirectoryAsync(".snapshot/x", ct), "mkdir beside the snapshots");
            Refused(await m.SymlinkAsync(".snapshot/one/x", "docs", ct), "symlink");
            Refused(await m.WriteAsync(".snapshot/one/docs/readme.txt", 0, Encoding.UTF8.GetBytes("x"), OpenNfsWriteStability.FileSync, ct), "write");
            Refused(await m.SetAttributesAsync(".snapshot/one/docs/readme.txt", new OpenNfsV3SetAttributes(mode: 511), ct), "chmod");
            Refused(await m.SetAttributesAsync(".snapshot/one/docs/readme.txt", new OpenNfsV3SetAttributes(sizeBytes: 0), ct), "truncate");
            Refused(await m.RemoveAsync(".snapshot/one/docs/readme.txt", ct), "remove");
            // OpenNFS looks whether the folder is empty before it asks to remove it.
            Check.Equal(OpenNfsV3Status.NotEmpty, (await m.RemoveDirectoryAsync(".snapshot/one", ct)).Status, "rmdir of a snapshot");
            Refused(await m.RenameAsync(".snapshot/one/docs/readme.txt", "docs/moved.txt", ct), "rename out");
            Refused(await m.RenameAsync("docs/readme.txt", ".snapshot/one/docs/moved.txt", ct), "rename in");
            Refused(await m.LinkAsync(".snapshot/one/docs/readme.txt", "docs/linked.txt", ct), "link out");
            Refused(await m.LinkAsync("docs/readme.txt", ".snapshot/one/docs/linked.txt", ct), "link in");
            Check.Equal(OpenNfsV3Status.AlreadyExists, (await m.MakeDirectoryAsync("docs/.snapshot", ct)).Status, "mkdir .snapshot");
            Check.False((await m.RenameAsync("docs/readme.txt", "docs/.snapshot", ct)).Ok, "rename to .snapshot");
            Check.False((await m.LinkAsync("docs/readme.txt", "docs/.snapshot", ct)).Ok, "link to .snapshot");
            Check.False((await m.RemoveDirectoryAsync("docs/.snapshot", ct)).Ok, "rmdir .snapshot");
            Check.Equal("readme", await TextAsync(m, ".snapshot/one/docs/readme.txt", ct), "nothing changed in the snapshot");
            Check.Equal("readme", await TextAsync(m, "docs/readme.txt", ct), "nor in the live folder");
        }

        private static async Task RealFolderAsync(NfsNode n, CancellationToken ct)
        {
            await NfsNodeSuite.PutObjectAsync(n, "docs/.snapshot/mine.txt", "mine", ct);
            await SnapshotAsync(n, "one", ct);
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            Check.Equal(".snapshot,readme.txt", Names(await m.ListAsync("docs", ct)), "a real one is listed");
            Check.Equal("mine", await TextAsync(m, "docs/.snapshot/mine.txt", ct), "and opened");
            Check.Equal("one", Names(await m.ListAsync(".snapshot", ct)), "the folder above still has its snapshots");
            Check.Equal("mine", await TextAsync(m, ".snapshot/one/docs/.snapshot/mine.txt", ct), "and the snapshot holds the real one");
        }

        private static async Task HandlesAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            Snapshot two = await SnapshotAsync(n, "two", ct);
            NfsTestResult live = await m.GetAttributesAsync("docs/readme.txt", ct);
            NfsTestResult first = await m.GetAttributesAsync(".snapshot/one/docs/readme.txt", ct);
            NfsTestResult second = await m.GetAttributesAsync(".snapshot/two/docs/readme.txt", ct);
            NfsTestResult again = await m.GetAttributesAsync(".snapshot/one/docs/readme.txt", ct);
            Check.True(first.Handle!.Length <= 64, "a handle fits NFSv3");
            Check.Equal(Convert.ToHexString(first.Handle!), Convert.ToHexString(again.Handle!), "the same handle each time");
            HashSet<ulong> ids = new HashSet<ulong> { live.Attributes!.FileId, first.Attributes!.FileId, second.Attributes!.FileId };
            Check.Equal(3, ids.Count, "the live file and each version have their own file ID");
            byte[] forged = (byte[])first.Handle!.Clone();
            forged[30] ^= 1;
            Check.True((await m.Client.Files.GetAttributesV3Async(forged, ct)).Status is OpenNfsV3Status.BadHandle or OpenNfsV3Status.Stale, "a forged handle");

            NfsTestResult folder = await m.HandleAsync(".snapshot/one/docs", ct);
            await n.Server.Server.ContainerSnapshots!.DeleteByIdAsync(one.Id, ct);
            await Task.Delay(SnapshotTreeService.FolderCacheMs + 200, ct);
            Check.Equal(OpenNfsV3Status.Stale, await StatusOfAsync(m, first.Handle!, ct), "a file of a deleted snapshot");
            Check.Equal(OpenNfsV3Status.Stale, await StatusOfAsync(m, folder.Handle!, ct), "a folder of a deleted snapshot");
            Check.Equal("two", Names(await m.ListAsync(".snapshot", ct)), "it is no longer listed");
            Check.Equal("readme", await TextAsync(m, ".snapshot/two/docs/readme.txt", ct), "the other one is untouched");

            Snapshot brief = await n.Server.Server.ContainerSnapshots!.CreateAsync(n.Container, new SnapshotCreateRequest { Name = "brief", ExpiresUtc = DateTime.UtcNow.AddSeconds(3) }, ct);
            await Task.Delay(SnapshotTreeService.FolderCacheMs + 100, ct);
            NfsTestResult kept = await m.GetAttributesAsync(".snapshot/brief/docs/readme.txt", ct);
            Ok(kept, "before it expires");
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            Check.Equal(OpenNfsV3Status.Stale, await StatusOfAsync(m, kept.Handle!, ct), "after it expired");
            Check.Equal("two", Names(await m.ListAsync(".snapshot", ct)), "an expired one is not listed");
        }

        private static async Task LinksAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            Ok(await m.LinkAsync("docs/readme.txt", "docs/second.txt", ct), "link");
            Ok(await m.SymlinkAsync("docs/to-readme", "readme.txt", ct), "symlink");
            await SnapshotAsync(n, "one", ct);
            Ok(await m.RemoveAsync("docs/second.txt", ct), "remove one name");
            NfsTestResult first = await m.GetAttributesAsync(".snapshot/one/docs/readme.txt", ct);
            NfsTestResult second = await m.GetAttributesAsync(".snapshot/one/docs/second.txt", ct);
            Check.Equal(first.Attributes!.FileId, second.Attributes!.FileId, "both names are one file");
            Check.Equal(2U, first.Attributes.LinkCount, "with two names");
            Check.Equal("readme", await TextAsync(m, ".snapshot/one/docs/second.txt", ct), "the removed name still reads");
            NfsTestResult link = await m.GetAttributesAsync(".snapshot/one/docs/to-readme", ct);
            Check.Equal(OpenNfsV3FileType.SymbolicLink, link.Attributes!.FileType, "a symbolic link");
            OpenNfsV3ReadLinkResult target = await m.Client.Files.ReadLinkV3Async(link.Handle!, ct);
            Check.Equal("readme.txt", target.TargetPath, "points where it did");
        }

        private static async Task ModeBitsAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount root = await n.MountAsync(0, 0, ct);
            await using NfsTestMount other = await n.MountAsync(_Other, _Other, ct);
            Ok(await root.SetAttributesAsync("docs/readme.txt", new OpenNfsV3SetAttributes(mode: 384, userId: _Owner, groupId: _Owner), ct), "0600");
            Ok(await root.MakeDirectoryAsync("closed", ct), "mkdir");
            Ok(await root.CreateFileAsync("closed/in.txt", ct), "create");
            Ok(await root.SetAttributesAsync("closed", new OpenNfsV3SetAttributes(mode: 448, userId: _Owner, groupId: _Owner), ct), "0700");
            await SnapshotAsync(n, "one", ct);
            Ok(await root.SetAttributesAsync("docs/readme.txt", new OpenNfsV3SetAttributes(mode: 420), ct), "0644");
            Ok(await root.SetAttributesAsync("closed", new OpenNfsV3SetAttributes(mode: 493), ct), "0755");
            Check.Equal("readme", await TextAsync(other, "docs/readme.txt", ct), "the live file opened up");
            Check.Equal(OpenNfsV3Status.AccessDenied, (await other.ReadAllAsync(".snapshot/one/docs/readme.txt", ct)).Status, "the version did not");
            Check.Equal(OpenNfsV3Status.AccessDenied, (await other.HandleAsync(".snapshot/one/closed/in.txt", ct)).Status, "nor the folder: search");
            Check.Equal(OpenNfsV3Status.AccessDenied, (await other.ListAsync(".snapshot/one/closed", ct)).Status, "nor the folder: list");
            await using NfsTestMount owner = await n.MountAsync(_Owner, _Owner, ct);
            Check.Equal("readme", await TextAsync(owner, ".snapshot/one/docs/readme.txt", ct), "its owner reads it");
            Check.Equal(384U, (await owner.GetAttributesAsync(".snapshot/one/docs/readme.txt", ct)).Attributes!.Mode & 4095U, "the recorded mode");

            // A folder closed now is closed to its snapshots as well.
            Ok(await root.SetAttributesAsync("docs", new OpenNfsV3SetAttributes(mode: 448), ct), "0700");
            Check.Equal(OpenNfsV3Status.AccessDenied, (await other.HandleAsync("docs/.snapshot", ct)).Status, "no way through a closed folder");
        }

        private static async Task FolderExportAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount all = await n.MountAsync(0, 0, ct);
            Ok(await all.MakeDirectoryAsync("team", ct), "mkdir team");
            await NfsNodeSuite.PutObjectAsync(n, "team/plan.txt", "ours", ct);
            Ok(await all.MakeDirectoryAsync("secret", ct), "mkdir secret");
            await NfsNodeSuite.PutObjectAsync(n, "secret/key.txt", "theirs", ct);
            await SnapshotAsync(n, "one", ct);
            Ok(await all.RenameAsync("team", "group", ct), "rename the folder");
            Ok(await all.RenameAsync("secret", "team", ct), "another folder takes its name");
            await SnapshotAsync(n, "two", ct);
            Ok(await all.MakeDirectoryAsync("fresh", ct), "mkdir fresh");

            string group = n.Container + "-group";
            await n.CreateExportAsync(group, new List<string> { _Loopback }, NfsSquashEnum.None, false, "group", ct);
            await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + group, 0, 0, ct))
            {
                Check.Equal("one,two", Names(await m.ListAsync(".snapshot", ct)), "versions from before and after the rename");
                Check.Equal("ours", await TextAsync(m, ".snapshot/one/plan.txt", ct), "found under its old name");
                Check.Equal(OpenNfsV3Status.NoEntry, (await m.HandleAsync(".snapshot/one/team", ct)).Status, "only the folder's own names");
            }
            string team = n.Container + "-team";
            await n.CreateExportAsync(team, new List<string> { _Loopback }, NfsSquashEnum.None, false, "team", ct);
            await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + team, 0, 0, ct))
            {
                Check.Equal("key.txt", Names(await m.ListAsync(".snapshot/one", ct)), "the folder that has the name now, not the one that had it");
            }
            string fresh = n.Container + "-fresh";
            await n.CreateExportAsync(fresh, new List<string> { _Loopback }, NfsSquashEnum.None, false, "fresh", ct);
            await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + fresh, 0, 0, ct))
            {
                Check.Equal(String.Empty, Names(await m.ListAsync(".snapshot", ct)), "a folder made later is in no snapshot");
            }
        }

        private static async Task LargeFolderAsync(NfsNode n, CancellationToken ct)
        {
            List<string> expected = new List<string>();
            List<Task> writes = new List<Task>();
            for (int i = 0; i < 700; i++)
            {
                string name = "f" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
                expected.Add(name);
                writes.Add(NfsNodeSuite.PutObjectAsync(n, "big/" + name, "x", ct));
                if (writes.Count == 16) await DrainAsync(writes);
            }
            for (int i = 0; i < 40; i++)
            {
                string name = "d" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
                expected.Add(name);
                for (int j = 0; j < 12; j++) writes.Add(NfsNodeSuite.PutObjectAsync(n, "big/" + name + "/n" + j, "x", ct));
                await DrainAsync(writes);
            }
            // One folder larger than a batch, and names around the separator's place in the order.
            for (int j = 0; j < 300; j++)
            {
                writes.Add(NfsNodeSuite.PutObjectAsync(n, "big/wide/n" + j, "x", ct));
                if (writes.Count == 16) await DrainAsync(writes);
            }
            foreach (string name in new[] { "wide-er", "wide.txt", "wide0", "zz" }) writes.Add(NfsNodeSuite.PutObjectAsync(n, "big/" + name, "x", ct));
            await DrainAsync(writes);
            expected.AddRange(new[] { "wide", "wide-er", "wide.txt", "wide0", "zz" });
            expected.Sort(StringComparer.Ordinal);
            await SnapshotAsync(n, "one", ct);
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            Check.Equal(String.Join(",", expected), Names(await m.ListAsync(".snapshot/one/big", ct)), "every name once");
            Check.Equal(300, (await m.ListAsync(".snapshot/one/big/wide", ct)).Names!.Count, "the wide folder");
        }

        private static async Task SettingsAsync(NfsNode n, CancellationToken ct)
        {
            Snapshot one = await SnapshotAsync(n, "one", ct);
            string old = SmbPreviousVersions.TokenOf(one.AsOfUtc!.Value) + "\\docs\\readme.txt";
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            await using SmbTestClient smb = await ShareAsync(n, n.Container, String.Empty, ct);
            NfsTestResult file = await m.GetAttributesAsync(".snapshot/one/docs/readme.txt", ct);
            Ok(file, "on by default");
            Check.Equal("readme", Text(await smb.Share.Files.ReadAllBytesAsync(old, ct)), "previous versions on by default");
            await PutSettingsAsync(n, "{\"NfsSnapshotDirectory\":false,\"SmbPreviousVersions\":false}", ct);
            Check.Equal(OpenNfsV3Status.NoEntry, (await m.HandleAsync(".snapshot", ct)).Status, ".snapshot off");
            Check.Equal(OpenNfsV3Status.Stale, await StatusOfAsync(m, file.Handle!, ct), "handles under it are stale");
            await FailsAsync(() => smb.Share.Files.ReadAllBytesAsync(old, ct), "previous versions off");
            await PutSettingsAsync(n, "{\"NfsSnapshotDirectory\":true,\"SmbPreviousVersions\":true}", ct);
            Check.Equal(OpenNfsV3Status.Ok, await StatusOfAsync(m, file.Handle!, ct), "and good again");
            Check.Equal("readme", Text(await smb.Share.Files.ReadAllBytesAsync(old, ct)), "previous versions on");
        }

        private static Task TokensAsync(NfsNode n, CancellationToken ct)
        {
            DateTime time = new DateTime(2026, 3, 7, 14, 30, 5, DateTimeKind.Utc);
            Check.Equal("@GMT-2026.03.07-14.30.05", SmbPreviousVersions.TokenOf(time.AddMilliseconds(900)), "a token holds whole seconds");
            Check.True(SmbPreviousVersions.TryFind("a\\@GMT-2026.03.07-14.30.05\\b\\c.txt", out string upTo, out string rest, out DateTime found), "a token inside a path");
            Check.Equal("a/@GMT-2026.03.07-14.30.05", upTo, "up to the token");
            Check.Equal("a/b/c.txt", rest, "without the token");
            Check.Equal(time, found, "its time");
            Check.False(SmbPreviousVersions.TryFind("a\\@GMT-2026.13.07-14.30.05", out _, out _, out _), "not a time");
            Check.False(SmbPreviousVersions.TryFind("a\\x@GMT-2026.03.07-14.30.05", out _, out _, out _), "not a whole name");

            List<SnapshotFolder> folders = new List<SnapshotFolder>();
            foreach (double seconds in new[] { 60.7, 60.2, 0.0 }) folders.Add(new SnapshotFolder(new Snapshot { Name = "at" + seconds, AsOfUtc = time.AddSeconds(seconds) }, String.Empty));
            Check.Equal("at60.7", SmbPreviousVersions.Find(folders, time.AddSeconds(60))!.Snapshot.Name, "the newest of a second");
            OpenCifsSharedFileKey live = new OpenCifsSharedFileKey("ctr_1", 7);
            Check.True(ReferenceEquals(live, SmbPreviousVersions.StateKeyOf(live)), "the key of a live file stays");
            Check.Equal(new OpenCifsSharedFileKey("ctr_1", 9), SmbPreviousVersions.StateKeyOf(new OpenCifsSharedFileKey("ctr_1@snapshot-01DCADF5D0F2A480", 9)), "a version is kept under its container");
            return Task.CompletedTask;
        }

        private static async Task VersionsAsync(NfsNode n, CancellationToken ct)
        {
            await using SmbTestClient smb = await ShareAsync(n, n.Container, String.Empty, ct);
            byte[] big = new byte[(2 * 1024 * 1024) + 33];
            new Random(25).NextBytes(big);
            await smb.Share.Files.WriteAllBytesAsync("docs\\big.bin", big, ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            string at = SmbPreviousVersions.TokenOf(one.AsOfUtc!.Value);
            await smb.Share.Files.WriteAllBytesAsync("docs\\readme.txt", Encoding.UTF8.GetBytes("changed"), ct);
            await smb.Share.Files.DeleteAsync("docs\\big.bin", ct);
            Check.Equal("readme", Text(await smb.Share.Files.ReadAllBytesAsync(at + "\\docs\\readme.txt", ct)), "the time first");
            Check.Equal("readme", Text(await smb.Share.Files.ReadAllBytesAsync("docs\\" + at + "\\readme.txt", ct)), "the time after the folder");
            Check.Equal("big.bin,readme.txt", await SmbNamesAsync(smb, at + "\\docs", ct), "the folder as it was");
            Check.Equal("docs", await SmbNamesAsync(smb, at, ct), "the share as it was");
            Check.False((await SmbNamesAsync(smb, String.Empty, ct)).Contains("GMT", StringComparison.Ordinal), "versions are not listed among files");
            OpenCifsClientFileMetadata meta = await smb.Share.Metadata.GetAttributesAsync(at + "\\docs\\big.bin", ct);
            Check.Equal((ulong)big.Length, meta.EndOfFile, "the old size");
            await FailsAsync(() => smb.Share.Files.ReadAllBytesAsync(at + "\\docs\\none.txt", ct), "a name it does not hold");
            await FailsAsync(() => smb.Share.Files.ReadAllBytesAsync("@GMT-2001.01.01-00.00.00\\docs\\readme.txt", ct), "a time without a snapshot");
            byte[] back = await smb.Share.Files.ReadAllBytesAsync(at + "\\docs\\big.bin", ct);
            Check.True(back.AsSpan().SequenceEqual(big), "a deleted file reads whole");
            await smb.Share.Files.WriteAllBytesAsync("docs\\big.bin", back, ct);
            Check.True((await smb.Share.Files.ReadAllBytesAsync("docs\\big.bin", ct)).AsSpan().SequenceEqual(big), "and is restored");

            await n.Server.Server.ContainerSnapshots!.DeleteByIdAsync(one.Id, ct);
            await Task.Delay(SnapshotTreeService.FolderCacheMs + 200, ct);
            await FailsAsync(() => smb.Share.Files.ReadAllBytesAsync(at + "\\docs\\readme.txt", ct), "after the snapshot is deleted");
        }

        private static async Task VersionsByTimeAsync(NfsNode n, CancellationToken ct)
        {
            await using SmbTestClient smb = await ShareAsync(n, n.Container, String.Empty, ct);
            await using SmbTestClient other = await SmbTestClient.ConnectAsync(n.Server.Settings!.Smb.Port, n.Container, _User, _Password, ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            DateTime at = one.AsOfUtc!.Value;
            await smb.Share.Files.WriteAllBytesAsync("docs\\readme.txt", Encoding.UTF8.GetBytes("changed"), ct);
            await smb.Share.Files.WriteAllBytesAsync("docs\\later.txt", new byte[1], ct);
            DateTime[] times = await smb.Share.PreviousVersions.ListAsync("docs\\readme.txt", ct);
            Check.Equal(SmbPreviousVersions.TokenOf(at), String.Join(",", Array.ConvertAll(times, SmbPreviousVersions.TokenOf)), "the versions of a file");
            Check.Equal("readme", Text(await smb.Share.PreviousVersions.ReadAllBytesAsync("docs\\readme.txt", times[0], ct)), "the old content, by the time listed");
            Check.Equal("readme", Text(await smb.Share.PreviousVersions.ReadAllBytesAsync("docs\\readme.txt", at, ct)), "and by the exact time");
            List<string> names = new List<string>();
            foreach (OpenCifsClientDirectoryEntry entry in await smb.Share.PreviousVersions.EnumerateDirectoryAsync("docs", at, null, ct)) if (entry.FileName != "." && entry.FileName != "..") names.Add(entry.FileName);
            Check.Equal("readme.txt", String.Join(",", names), "the folder as it was");
            await Warden.WardenSmbFixture.RefusedAsync(() => smb.Share.PreviousVersions.ReadAllBytesAsync("docs\\later.txt", at, ct), NtStatus.ObjectNameNotFound, "a name it does not hold");
            await Warden.WardenSmbFixture.RefusedAsync(() => smb.Share.PreviousVersions.ReadAllBytesAsync("docs\\readme.txt", at.AddYears(-20), ct), NtStatus.ObjectNameNotFound, "a time without a snapshot");

            // The open is granted, as Windows does; the write is not.
            OpenCifsClientOpenHandle version = await smb.Connection.OpenPreviousVersionAsync(smb.Tree, "docs\\readme.txt", at, SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateOptions.NonDirectoryFile, ct);
            await Warden.WardenSmbFixture.RefusedAsync(() => smb.Connection.WriteAsync(version, new byte[1], 0, ct), NtStatus.MediaWriteProtected, "a write");
            await FailsAsync(() => other.OpenAsync(SmbPreviousVersions.TokenOf(at) + "/docs/readme.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), "the same version by its path, open without sharing");
            OpenCifsClientOpenHandle live = await other.OpenAsync("docs/readme.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct);
            await other.Connection.CloseAsync(live, false, ct);
            Check.Equal(1, (await n.Server.Server.FileState!.Smb.ReadStatisticsAsync(ct)).Opens, "the open is recorded");
            await smb.Connection.CloseAsync(version, false, ct);
            Check.Equal("changed", Text(await smb.Share.Files.ReadAllBytesAsync("docs\\readme.txt", ct)), "the live file is as it was");

            await PutSettingsAsync(n, "{\"SmbPreviousVersions\":false}", ct);
            Check.Equal(0, (await smb.Share.PreviousVersions.ListAsync("docs\\readme.txt", ct)).Length, "none are listed when the setting is off");
            await FailsAsync(() => smb.Share.PreviousVersions.ReadAllBytesAsync("docs\\readme.txt", at, ct), "or open");
            await PutSettingsAsync(n, "{\"SmbPreviousVersions\":true}", ct);
            version = await smb.Connection.OpenPreviousVersionAsync(smb.Tree, "docs\\readme.txt", at, cancellationToken: ct);
            await n.Server.Server.ContainerSnapshots!.DeleteByIdAsync(one.Id, ct);
            await Task.Delay(SnapshotTreeService.FolderCacheMs + 200, ct);
            await FailsAsync(() => smb.Connection.ReadAsync(version, 4, 0, 0, ct), "an open of a deleted snapshot");
            await smb.Connection.CloseAsync(version, false, ct);
            Check.Equal(0, (await n.Server.Server.FileState!.Smb.ReadStatisticsAsync(ct)).Opens, "nothing is left");
        }

        private static async Task VersionsReadOnlyAsync(NfsNode n, CancellationToken ct)
        {
            await using SmbTestClient smb = await ShareAsync(n, n.Container, String.Empty, ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            string at = SmbPreviousVersions.TokenOf(one.AsOfUtc!.Value);
            await FailsAsync(() => smb.Share.Files.WriteAllBytesAsync(at + "\\docs\\readme.txt", new byte[1], ct), "overwrite");
            await FailsAsync(() => smb.Share.Files.WriteAllBytesAsync(at + "\\docs\\x.txt", new byte[1], ct), "create");
            await FailsAsync(() => smb.OpenAsync(at + "\\docs\\readme.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), "open for writing");
            await FailsAsync(() => smb.Share.Directories.CreateAsync(at + "\\x", ct), "make a folder");
            await FailsAsync(() => smb.Share.Files.DeleteAsync(at + "\\docs\\readme.txt", ct), "delete");
            await FailsAsync(() => smb.Share.Files.RenameAsync(at + "\\docs\\readme.txt", "docs\\y.txt", false, ct), "rename out");
            await FailsAsync(() => smb.Share.Files.RenameAsync("docs\\readme.txt", at + "\\docs\\y.txt", false, ct), "rename in");
            Check.Equal("readme", Text(await smb.Share.Files.ReadAllBytesAsync(at + "\\docs\\readme.txt", ct)), "the version is as it was");
            Check.Equal("readme", Text(await smb.Share.Files.ReadAllBytesAsync("docs\\readme.txt", ct)), "and the live file");
        }

        private static async Task SmbStateAsync(NfsNode n, CancellationToken ct)
        {
            await using SmbTestClient a = await ShareAsync(n, n.Container, String.Empty, ct);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(n.Server.Settings!.Smb.Port, n.Container, _User, _Password, ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            Snapshot two = await SnapshotAsync(n, "two", ct);
            string old = SmbPreviousVersions.TokenOf(one.AsOfUtc!.Value) + "/docs/readme.txt";
            string later = SmbPreviousVersions.TokenOf(two.AsOfUtc!.Value) + "/docs/readme.txt";

            // The live file is taken whole: the versions open, and the other way.
            OpenCifsClientOpenHandle live = await a.OpenAsync("docs/readme.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct);
            OpenCifsClientOpenHandle version = await b.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct);
            Check.Equal("readme", Text(await b.Connection.ReadAsync(version, 6, 0, 0, ct)), "a version of a file open without sharing reads");
            await a.Connection.WriteAsync(live, Encoding.UTF8.GetBytes("live"), 0, ct);
            await a.Connection.CloseAsync(live, false, ct);
            await a.Share.Files.WriteAllBytesAsync("docs\\readme.txt", Encoding.UTF8.GetBytes("again"), ct);
            await FailsAsync(() => a.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), "the same version, open without sharing");
            OpenCifsClientOpenHandle other = await a.OpenAsync(later, SmbTestClient.ReadOnly, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct);
            await a.Connection.CloseAsync(other, false, ct);
            await b.Connection.CloseAsync(version, false, ct);

            live = await a.OpenAsync("docs/readme.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct);
            version = await a.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct);
            other = await b.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct);
            await a.Connection.LockAsync(live, Exclusive(0, 5), ct);
            await b.Connection.LockAsync(other, Exclusive(0, 5), ct);
            await FailsAsync(() => a.Connection.LockAsync(version, Exclusive(4, 1), ct), "a lock on the version against another client's");
            await a.Connection.LockAsync(version, Exclusive(5, 1), ct);

            // Its snapshot goes while they hold it.
            await n.Server.Server.ContainerSnapshots!.DeleteByIdAsync(one.Id, ct);
            await Task.Delay(SnapshotTreeService.FolderCacheMs + 200, ct);
            await b.Connection.CloseAsync(other, false, ct);
            await a.Connection.CloseAsync(version, false, ct);
            await a.Connection.CloseAsync(live, false, ct);
            FileStateStatistics left = await n.Server.Server.FileState!.Smb.ReadStatisticsAsync(ct);
            Check.Equal("0 opens, 0 locks", left.Opens + " opens, " + left.Locks + " locks", "nothing is left");
        }

        private static async Task NfsStateAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount m = await n.MountAsync(0, 0, ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            byte[] live = (await m.HandleAsync("docs/readme.txt", ct)).Handle!;
            byte[] old = (await m.HandleAsync(".snapshot/one/docs/readme.txt", ct)).Handle!;
            await using NfsLockClient a = await NfsLockClient.ConnectAsync(_Loopback, n.Server.Settings!.Nfs.LockManagerPort, ct);
            await using NfsLockClient b = await NfsLockClient.ConnectAsync(_Loopback, n.Server.Settings!.Nfs.LockManagerPort, ct);
            Check.Equal(OpenNfsNlmV4Status.Granted, await a.LockAsync(live, "host-a", 1, 0, 0, true, false, ct), "NLM on the live file");
            Check.Equal(OpenNfsNlmV4Status.Granted, await b.LockAsync(old, "host-b", 1, 0, 5, true, false, ct), "the same bytes of its version");
            Check.Equal(OpenNfsNlmV4Status.Denied, await a.LockAsync(old, "host-a", 1, 4, 1, true, false, ct), "the version against another client");
            Check.Equal(OpenNfsNlmV4Status.Granted, await a.UnlockAsync(live, "host-a", 1, 0, 0, ct), "unlock");
            Check.Equal(OpenNfsNlmV4Status.Granted, await b.UnlockAsync(old, "host-b", 1, 0, 5, ct), "unlock of the version");

            await using NfsTestMount second = await n.MountAsync(0, 0, ct);
            NfsV40TestClient writer = await NfsV40TestClient.StartAsync(m.Client, "four-a", n.ExportName + "/docs", ct);
            NfsV40TestClient reader = await NfsV40TestClient.StartAsync(second.Client, "four-b", n.ExportName + "/.snapshot/one/docs", ct);
            NfsV40TestClient third = await NfsV40TestClient.StartAsync(m.Client, "four-c", n.ExportName + "/.snapshot/one/docs", ct);
            (OpenNfsV40Status Status, OpenNfsV40StateId? State) held = await writer.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.Both, ct);
            Check.Equal(OpenNfsV40Status.Ok, held.Status, "NFSv4 on the live file, denying all");
            (OpenNfsV40Status Status, OpenNfsV40StateId? State) read = await reader.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.Both, ct);
            Check.Equal(OpenNfsV40Status.Ok, read.Status, "its version, denying all");
            Check.Equal(OpenNfsV40Status.ShareDenied, (await third.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct)).Status, "the version against another client");
            Check.Equal(OpenNfsV40Status.Ok, await writer.CloseAsync(live, held.State!, ct), "CLOSE");
            Check.Equal(OpenNfsV40Status.Ok, await reader.CloseAsync(old, read.State!, ct), "CLOSE of the version");
            FileStateStatistics left = await n.Server.Server.FileState!.Nfs.ReadStatisticsAsync(DateTimeOffset.UtcNow, ct);
            Check.Equal("0 opens, 0 locks", left.Opens + " opens, " + left.Locks + " locks", "nothing is left");
        }

        private static Smb2LockElement[] Exclusive(ulong offset, ulong length)
        {
            return new Smb2LockElement[] { new Smb2LockElement { Offset = offset, Length = length, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } };
        }

        private static async Task FolderShareAsync(NfsNode n, CancellationToken ct)
        {
            await using NfsTestMount all = await n.MountAsync(0, 0, ct);
            Ok(await all.MakeDirectoryAsync("team", ct), "mkdir team");
            await NfsNodeSuite.PutObjectAsync(n, "team/plan.txt", "ours", ct);
            Ok(await all.MakeDirectoryAsync("secret", ct), "mkdir secret");
            await NfsNodeSuite.PutObjectAsync(n, "secret/key.txt", "theirs", ct);
            Snapshot one = await SnapshotAsync(n, "one", ct);
            string at = SmbPreviousVersions.TokenOf(one.AsOfUtc!.Value);
            Ok(await all.RenameAsync("team", "group", ct), "rename");
            Ok(await all.RenameAsync("secret", "team", ct), "another folder takes its name");
            await using SmbTestClient group = await ShareAsync(n, n.Container + "-g", "group", ct);
            Check.Equal("plan.txt", await SmbNamesAsync(group, at, ct), "the folder under its old name");
            Check.Equal("ours", Text(await group.Share.Files.ReadAllBytesAsync(at + "\\plan.txt", ct)), "its file");
            await FailsAsync(() => group.Share.Files.ReadAllBytesAsync(at + "\\..\\secret\\key.txt", ct), "no way up");
            await using SmbTestClient team = await ShareAsync(n, n.Container + "-t", "team", ct);
            Check.Equal("key.txt", await SmbNamesAsync(team, at, ct), "the folder that has the name now");
        }

        private static async Task AnyCaseAsync(NfsNode n, CancellationToken ct)
        {
            HttpClient http = n.Server.Client;
            string container = "any" + Guid.NewGuid().ToString("N").Substring(0, 12);
            using (StringContent body = new StringContent("{\"Name\":\"" + container + "\",\"NameCase\":\"Insensitive\"}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage made = await http.PutAsync("/v1.0/containers", body, ct)) Check.True((int)made.StatusCode < 300, "create the container");
            using (StringContent text = new StringContent("mixed", Encoding.UTF8, "text/plain"))
            using (HttpResponseMessage put = await http.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString("Docs/ReadMe.txt"), text, ct)) Check.True((int)put.StatusCode < 300, "put");
            Snapshot one = await n.Server.Server.ContainerSnapshots!.CreateAsync(container, new SnapshotCreateRequest { Name = "one" }, ct);
            await n.Server.Server.NfsExports!.CreateAsync(new NfsExportRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { _Loopback }, Squash = NfsSquashEnum.None }, ct);
            await using NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + container, 0, 0, ct);
            Check.Equal("mixed", await TextAsync(m, ".snapshot/one/docs/README.TXT", ct), "over NFS");
            await using SmbTestClient smb = await ShareAsync(n, container, String.Empty, ct, container);
            Check.Equal("mixed", Text(await smb.Share.Files.ReadAllBytesAsync(SmbPreviousVersions.TokenOf(one.AsOfUtc!.Value) + "\\DOCS\\readme.txt", ct)), "over SMB");
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<NfsNode, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, id, id + " " + name, async ct =>
            {
                NfsNode node = await NfsNode.StartAsync(settings =>
                {
                    NfsNodeSuite.EnableNfs(settings);
                    settings.Smb.Enabled = true;
                    settings.Smb.Hostname = _Loopback;
                    settings.Smb.Port = NfsNodeSuite.FreePort();
                }, ct).ConfigureAwait(false);
                await using (node)
                {
                    await node.Server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _User, Uid = _Owner, Gid = _Owner, Password = _Password }, ct).ConfigureAwait(false);
                    await body(node, ct).ConfigureAwait(false);
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static async Task<Snapshot> SnapshotAsync(NfsNode n, string name, CancellationToken ct)
        {
            Snapshot snapshot = await n.Server.Server.ContainerSnapshots!.CreateAsync(n.Container, new SnapshotCreateRequest { Name = name }, ct).ConfigureAwait(false);
            // Folders keep their list of snapshots for this long.
            await Task.Delay(SnapshotTreeService.FolderCacheMs + 100, ct).ConfigureAwait(false);
            return snapshot;
        }

        private static async Task<SmbTestClient> ShareAsync(NfsNode n, string name, string path, CancellationToken ct, string? container = null)
        {
            await n.Server.Server.SmbShares!.CreateAsync(new SmbShareRequest
            {
                Name = name,
                ContainerName = container ?? n.Container,
                Path = path,
                ClientNetworks = new List<string> { _Loopback + "/32" },
                Accounts = new List<string> { _User }
            }, ct).ConfigureAwait(false);
            await n.Server.Server.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            return await SmbTestClient.ConnectAsync(n.Server.Settings!.Smb.Port, name, _User, _Password, ct).ConfigureAwait(false);
        }

        private static async Task PutSettingsAsync(NfsNode n, string body, CancellationToken ct)
        {
            using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await n.Server.Client.PutAsync("/v1.0/admin/settings", content, ct).ConfigureAwait(false))
            {
                Check.True((int)response.StatusCode < 300, "settings answered " + (int)response.StatusCode + ": " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }

        private static async Task DrainAsync(List<Task> tasks)
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
            tasks.Clear();
        }

        private static async Task<OpenNfsV3Status> StatusOfAsync(NfsTestMount m, byte[] handle, CancellationToken ct)
        {
            try
            {
                return (await m.Client.Files.GetAttributesV3Async(handle, ct).ConfigureAwait(false)).Status;
            }
            catch (OpenNfsV3StatusException ex)
            {
                return ex.Status;
            }
        }

        private static async Task<string> TextAsync(NfsTestMount m, string path, CancellationToken ct)
        {
            NfsTestResult read = await m.ReadAllAsync(path, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV3Status.Ok, read.Status, "read " + path);
            return Encoding.UTF8.GetString(read.Data!);
        }

        private static async Task<string> SmbNamesAsync(SmbTestClient smb, string path, CancellationToken ct)
        {
            OpenCifsClientDirectoryEntry[] entries = await smb.Share.Directories.EnumerateAsync(path, null, ct).ConfigureAwait(false);
            return String.Join(",", entries.Select(e => e.FileName).Where(name => name != "." && name != "..").OrderBy(name => name, StringComparer.Ordinal));
        }

        private static async Task FailsAsync(Func<Task> action, string what)
        {
            bool failed = false;
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed = true;
            }
            Check.True(failed, "refused: " + what);
        }

        private static string Text(byte[] data)
        {
            return Encoding.UTF8.GetString(data);
        }

        private static string Names(NfsTestResult result)
        {
            Check.Equal(OpenNfsV3Status.Ok, result.Status, "list");
            return String.Join(",", result.Names!);
        }

        private static void Ok(NfsTestResult result, string what)
        {
            Check.Equal(OpenNfsV3Status.Ok, result.Status, what);
        }

        private static void Refused(NfsTestResult result, string what)
        {
            Check.Equal(OpenNfsV3Status.AccessDenied, result.Status, what);
        }

        #endregion
    }
}
