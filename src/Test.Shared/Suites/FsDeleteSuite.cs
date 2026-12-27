namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Deleting files and folders with everything in them in one call (archive/FILE_PROTOCOLS_PLAN.md FP28), in both modes. Killed controllers
    /// are in <see cref="JobKindsSuite"/>, and the routes in <see cref="FsApiSuite"/>.
    /// </summary>
    public static class FsDeleteSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsDelete";

        #endregion

        #region Private-Members

        // PEPPERX_DELETE_SIZE times a larger folder.
        private static readonly int _BigFolder = Int32.TryParse(Environment.GetEnvironmentVariable("PEPPERX_DELETE_SIZE"), out int size) ? size : 2100;
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(60 + (_BigFolder / 50));

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(SuiteId, "Deleting folders with everything in them (FP28)", new List<TestCaseDescriptor>
            {
                DbTest.StackCase(SuiteId, "Tree", "Files, links, and nested folders go, a link's target and a hard link's other name stay, and the count is right", TreeAsync),
                DbTest.StackCase(SuiteId, "BigFolder", "A folder of several pages goes, and its explicit and implicit subfolders", BigFolderAsync),
                DbTest.StackCase(SuiteId, "SmallSteps", "Every step may be the last of its controller: a tree goes in steps of one name that know only the cursor", SmallStepsAsync),
                DbTest.StackCase(SuiteId, "EntriesOfRequest", "Entries by path, by folder and name, and by bytes; overlapping ones count once; an unknown one is reported and the others go", EntriesOfRequestAsync),
                DbTest.StackCase(SuiteId, "Refused", "A malformed request deletes nothing", RefusedAsync),
                DbTest.StackCase(SuiteId, "Cancelled", "A stopped delete keeps what it has not reached", CancelledAsync),
                DbTest.StackCase(SuiteId, "GoesOn", "A delete that takes longer than the call goes on by itself", GoesOnAsync),
                DbTest.StackCase(SuiteId, "Moved", "A folder renamed while it is being deleted keeps the rest, and one that takes its name is not touched", MovedAsync),
                DbTest.StackCase(SuiteId, "Replaced", "A file replaced between the request and its turn is left", ReplacedAsync),
                DbTest.StackCase(SuiteId, "WrittenMeanwhile", "Files written into the folder meanwhile go too; with no end to them the folder stays and says so", WrittenMeanwhileAsync),
                DbTest.StackCase(SuiteId, "Versioned", "In a versioned container every file gets a delete marker and keeps its versions", VersionedAsync),
                DbTest.StackCase(SuiteId, "VersionedHistory", "In a versioned container a deleted name leaves its folder, a folder with none left goes, and a file written there again continues its history", VersionedHistoryAsync),
                DbTest.StackCase(SuiteId, "OpenFile", "A file a file client has open loses its name and keeps its content until the close", OpenFileAsync),
                DbTest.StackCase(SuiteId, "NameCase", "A case-insensitive container finds the folder in any case", NameCaseAsync),
                DbTest.StackCase(SuiteId, "ErrorRetried", "A step that fails is tried again and the delete completes", ErrorRetriedAsync),
                DbTest.StackCase(SuiteId, "OtherJobs", "Only a file delete of the same container can be read or stopped", OtherJobsAsync),
                DbTest.StackCase(SuiteId, "ContainerGone", "A delete whose container is deleted meanwhile ends", ContainerGoneAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static async Task TreeAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            string binary = RedisKeyCodec.Decode(new byte[] { (byte)'t', (byte)'/', 0xFF, 0xFE, (byte)'x' });
            await WriteAsync(stack, c, ct, "t/a", "t/b", "t/sub/deep/c", "t/sub/d", "t/z", binary, "outside/target", "outside/linked", "t-sibling", "top").ConfigureAwait(false);
            await FolderAsync(stack, c, "t/empty", ct).ConfigureAwait(false);
            await FolderAsync(stack, c, "t/sub/explicit", ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "t/link", new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = "../outside" }, ct).ConfigureAwait(false);
            await stack.Namespace.LinkAsync(c, "outside/linked", "t/second-name", ct).ConfigureAwait(false);

            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false);
            Expect(status, JobStateEnum.Completed, 13, 0);
            Check.True(status.CompletedUtc.HasValue, "it says when it ended");
            Check.Equal("outside, t-sibling, top", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "what is left");
            Check.Equal("linked, target", await NamesAsync(stack, id, "outside", ct).ConfigureAwait(false), "the link was not followed");
            Check.Equal("content of outside/linked", await UnifiedStorageSuite.ReadAllAsync(stack, c, "outside/linked", ct).ConfigureAwait(false), "the other name of a hard-linked file reads");
            Check.Equal(4, (await KeysAsync(stack, c, ct).ConfigureAwait(false)).Count, "keys left for every protocol");

            // Again: there is nothing.
            status = await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false);
            Expect(status, JobStateEnum.Completed, 0, 1);
            Check.Equal(ApiErrorEnum.NotFound, status.Failures[0].Error, "not found");
        }

        private static async Task BigFolderAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await Parallel.ForAsync(0, _BigFolder, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (i, token) =>
            {
                string name = i % 50 == 0 ? "big/f" + i.ToString("D5") + "/inner" : "big/f" + i.ToString("D5");
                await UnifiedStorageSuite.WriteAsync(stack, c, name, "x", token).ConfigureAwait(false);
            }).ConfigureAwait(false);
            long start = Stopwatch.GetTimestamp();
            FileDeleteStatus status = await EndedAsync(stack, c, await stack.Files.DeleteAsync(c, Paths("big"), ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            Console.WriteLine("DeleteLargeFolder: " + status.Deleted + " names deleted in " + Stopwatch.GetElapsedTime(start).TotalSeconds.ToString("F1") + " s");
            Expect(status, JobStateEnum.Completed, _BigFolder + (_BigFolder / 50) + 1, 0);
            Check.Equal("", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "nothing is left");
        }

        private static async Task SmallStepsAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/a", "t/b/1", "t/b/2/x", "t/b/2/y", "t/b/3", "t/c", "t/d/4", "t/e", "one", "two", "u/v/w/x", "keep").ConfigureAwait(false);
            await FolderAsync(stack, c, "t/b/none", ct).ConfigureAwait(false);
            List<FsEntry> entries = new List<FsEntry>();
            foreach (string path in new string[] { "one", "t", "two", "u" }) entries.Add((await stack.Db.Namespace!.LookupAsync(id, path, ct).ConfigureAwait(false))!);
            JobCreateResult created = await stack.Jobs.CreateAsync(new JobCreate { Kind = JobKinds.FileDelete, ContainerId = id, Unit = "names", Payload = FileDeleteProgress.PayloadFor(entries, null, new List<FileDeleteFailure>()) }, ct).ConfigureAwait(false);
            int steps = 0;
            while (steps++ < 200 && (await stack.Files.ReadDeleteAsync(c, created.Job.Id, ct).ConfigureAwait(false)).State is JobStateEnum.Queued or JobStateEnum.Running)
                await stack.Jobs.RunOneStepAsync(JobKinds.FileDelete, 1, ct).ConfigureAwait(false);
            Expect(await stack.Files.ReadDeleteAsync(c, created.Job.Id, ct).ConfigureAwait(false), JobStateEnum.Completed, 19, 0);
            Check.True(steps > 15, "in small steps: " + steps);
            Check.Equal("keep", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "what is left");
        }

        private static async Task EntriesOfRequestAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            string binary = RedisKeyCodec.Decode(new byte[] { 0xFF, (byte)'a' });
            string binaryPath = RedisKeyCodec.Decode(new byte[] { (byte)'d', (byte)'/', 0xFF, (byte)'b' });
            await WriteAsync(stack, c, ct, "d/one", "d/two", "e/f/g", "file", "folder/x", "keep", binary, binaryPath).ConfigureAwait(false);
            long d = (await stack.Db.Namespace!.LookupAsync(id, "d", ct).ConfigureAwait(false))!.ObjectId;
            FileDeleteRequest request = new FileDeleteRequest();
            request.Entries.Add(new FileEntryReference { ParentId = d, Name = "one", ExpectKind = FileKindEnum.File });
            request.Entries.Add(new FileEntryReference { NameBase64 = RedisKeyCodec.ToBase64(binary) });
            request.Entries.Add(new FileEntryReference { PathBase64 = RedisKeyCodec.ToBase64(binaryPath) });
            request.Entries.Add(new FileEntryReference { Path = "e/f/g" });
            request.Entries.Add(new FileEntryReference { Path = "/e/" , ExpectKind = FileKindEnum.Directory });
            request.Entries.Add(new FileEntryReference { Path = "e" });
            request.Entries.Add(new FileEntryReference { Path = "file", ExpectKind = FileKindEnum.Directory });
            request.Entries.Add(new FileEntryReference { Path = "folder", ExpectKind = FileKindEnum.File });
            request.Entries.Add(new FileEntryReference { Path = "no/such" });
            request.Entries.Add(new FileEntryReference { Path = "keep/inside" });
            request.Entries.Add(new FileEntryReference { ParentId = 987654321, Name = "x" });
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, request, ct).ConfigureAwait(false);
            // d/one, two names that are not text, e/f/g, e/f, e.
            Expect(status, JobStateEnum.Completed, 6, 5);
            Check.Equal("file NotADirectory, folder IsADirectory, no/such NotFound, keep/inside NotADirectory, x StaleObject", String.Join(", ", status.Failures.Select(f => f.Path + " " + f.Error)), "the failures");
            Check.Equal("d, file, folder, keep", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "what is left");
            Check.Equal("two", await NamesAsync(stack, id, "d", ct).ConfigureAwait(false), "in d");

            // A folder that held nothing else stays, as when a file client removes its last file.
            Expect(await stack.Files.DeleteAsync(c, Paths("d/two"), ct).ConfigureAwait(false), JobStateEnum.Completed, 1, 0);
            Check.Equal("d, file, folder, keep", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "the emptied folder stays");
        }

        private static async Task RefusedAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "a", "b").ConfigureAwait(false);
            foreach (FileEntryReference bad in new FileEntryReference[]
            {
                new FileEntryReference { Path = "" },
                new FileEntryReference { Path = "/" },
                new FileEntryReference(),
                new FileEntryReference { Path = "b", Name = "b" },
                new FileEntryReference { Path = "b", ParentId = 0 },
                new FileEntryReference { Name = "x/y" },
                new FileEntryReference { ParentId = -1, Name = "b" },
                new FileEntryReference { Path = "b", PathBase64 = RedisKeyCodec.ToBase64("a") },
                new FileEntryReference { Path = "b", ExpectKind = FileKindEnum.Symlink }
            })
            {
                FileDeleteRequest request = Paths("a");
                request.Entries.Add(bad);
                await Check.ThrowsAsync<ArgumentException>(() => stack.Files.DeleteAsync(c, request, ct), "refused").ConfigureAwait(false);
            }
            FileDeleteRequest up = Paths("a", "../b");
            await Check.ThrowsAsync<InvalidKeyException>(() => stack.Files.DeleteAsync(c, up, ct), "a path that leaves").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentException>(() => stack.Files.DeleteAsync(c, new FileDeleteRequest(), ct), "no entries").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentException>(() => stack.Files.DeleteAsync(c, Paths(Enumerable.Repeat("a", FileSystemApiService.MaxBatchEntries + 1).ToArray()), ct), "too many").ConfigureAwait(false);
            await Check.ThrowsAsync<ContainerNotFoundException>(() => stack.Files.DeleteAsync("no-such-container", Paths("a"), ct), "no container").ConfigureAwait(false);
            Check.Equal("a, b", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "nothing was deleted");
        }

        private static async Task CancelledAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await ManyAsync(stack, c, "t", 700, ct).ConfigureAwait(false);
            TaskCompletionSource<string> started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            stack.Jobs.Checkpoint = async (context, point) =>
            {
                if (point != "files-chunk") return;
                started.TrySetResult(context.Job.Id);
                await go.Task.ConfigureAwait(false);
            };
            Task<FileDeleteStatus> deleting = stack.Files.DeleteAsync(c, Paths("t"), ct);
            string job = await started.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
            FileDeleteStatus stopping = await stack.Files.CancelDeleteAsync(c, job, ct).ConfigureAwait(false);
            Check.True(stopping.CancelRequested && stopping.State == JobStateEnum.Running, "it is stopping: " + stopping.State);
            go.SetResult();
            FileDeleteStatus status = await EndedAsync(stack, c, await deleting.ConfigureAwait(false), ct).ConfigureAwait(false);
            stack.Jobs.Checkpoint = null;
            Check.Equal(JobStateEnum.Cancelled, status.State, "state");
            Check.False(status.CancelRequested, "it has stopped");
            long left = (await stack.Db.Namespace!.CountNamesAsync(id, "t", null, null, ct).ConfigureAwait(false)).Total;
            Check.True(left > 0 && left < 700, "part of it is left: " + left);
            Check.Equal(700 - left, status.Deleted, "and the count says how much went");
            Check.Equal(JobStateEnum.Cancelled, (await stack.Files.CancelDeleteAsync(c, job, ct).ConfigureAwait(false)).State, "stopping it again changes nothing");

            Expect(await EndedAsync(stack, c, await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false), ct).ConfigureAwait(false), JobStateEnum.Completed, left + 1, 0);
        }

        private static async Task GoesOnAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/a", "t/b").ConfigureAwait(false);
            TaskCompletionSource go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            stack.Jobs.Checkpoint = (_, point) => point == "files-deleted" ? go.Task : Task.CompletedTask;
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("t"), ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal(JobStateEnum.Running, status.State, "the call does not wait for the end");
            go.SetResult();
            Expect(await EndedAsync(stack, c, status, ct).ConfigureAwait(false), JobStateEnum.Completed, 3, 0);
        }

        private static async Task MovedAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await ManyAsync(stack, c, "t", 1200, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "last").ConfigureAwait(false);
            int seen = 0;
            stack.Jobs.Checkpoint = async (_, point) =>
            {
                if (point != "files-chunk" || Interlocked.Increment(ref seen) != 2) return;
                await stack.Namespace.RenameAsync(c, "t", "moved", false, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "t/f99999", "somebody else's", ct).ConfigureAwait(false);
            };
            FileDeleteStatus status = await EndedAsync(stack, c, await stack.Files.DeleteAsync(c, Paths("t", "last"), ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            stack.Jobs.Checkpoint = null;
            Check.Equal(JobStateEnum.Completed, status.State, "state");
            Check.Equal("t StaleObject", String.Join(", ", status.Failures.Select(f => f.Path + " " + f.Error)), "the folder is reported");
            Check.True(status.Failures[0].Message.Contains("moved to 'moved'", StringComparison.Ordinal), status.Failures[0].Message);
            Check.Equal("moved, t", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "both folders stay, and the other entry went");
            Check.Equal("somebody else's", await UnifiedStorageSuite.ReadAllAsync(stack, c, "t/f99999", ct).ConfigureAwait(false), "the new folder's file");
            Check.Equal(1201 - status.Deleted, (await stack.Db.Namespace!.CountNamesAsync(id, "moved", null, null, ct).ConfigureAwait(false)).Total, "the moved folder keeps the rest");
        }

        private static async Task ReplacedAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "first/x", "a", "b", "gone", "c").ConfigureAwait(false);
            int seen = 0;
            stack.Jobs.Checkpoint = async (_, point) =>
            {
                if (point != "files-chunk" || Interlocked.Increment(ref seen) != 1) return;
                await stack.Namespace.RemoveAsync(c, "a", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "a", "new", ct).ConfigureAwait(false);
                await stack.Namespace.RenameAsync(c, "b", "b2", false, ct).ConfigureAwait(false);
                await stack.Namespace.RemoveAsync(c, "gone", ct).ConfigureAwait(false);
            };
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("first", "a", "b", "gone", "c"), ct).ConfigureAwait(false);
            stack.Jobs.Checkpoint = null;
            Expect(status, JobStateEnum.Completed, 3, 2);
            Check.Equal("a StaleObject, b StaleObject", String.Join(", ", status.Failures.Select(f => f.Path + " " + f.Error)), "the failures");
            Check.Equal("a, b2", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "what is left");
        }

        private static async Task WrittenMeanwhileAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/m", "t/s/m").ConfigureAwait(false);
            int seen = 0;
            // Behind the place where the delete is, once.
            stack.Jobs.Checkpoint = async (_, point) =>
            {
                if (point == "files-chunk" && Interlocked.Increment(ref seen) == 2) await UnifiedStorageSuite.WriteAsync(stack, c, "t/a", "late", ct).ConfigureAwait(false);
            };
            Expect(await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false), JobStateEnum.Completed, 5, 0);
            Check.Equal("", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "the late file went too");

            await WriteAsync(stack, c, ct, "t/m", "t/s/m").ConfigureAwait(false);
            // Every time, always behind.
            stack.Jobs.Checkpoint = (_, point) => point == "files-chunk" ? UnifiedStorageSuite.WriteAsync(stack, c, "t/a", "again", ct) : Task.CompletedTask;
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false);
            stack.Jobs.Checkpoint = null;
            Check.Equal(JobStateEnum.Completed, status.State, "it ends");
            Check.Equal("t NotEmpty", String.Join(", ", status.Failures.Select(f => f.Path + " " + f.Error)), "the folder is reported");
            Check.Equal("a", await NamesAsync(stack, id, "t", ct).ConfigureAwait(false), "with what was written");
        }

        private static async Task VersionedAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/a", "t/s/b").ConfigureAwait(false);
            string version = (await stack.Reads.ReadMetadataAsync(c, "t/a", ct).ConfigureAwait(false))!.VersionId!;
            Expect(await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false), JobStateEnum.Completed, 4, 0);
            Check.Equal("", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "no names");
            Container after = (await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!;
            Check.True(after.DeleteMarkerCount >= 2, "delete markers: " + after.DeleteMarkerCount);
            await using (ObjectReadHandle? old = await stack.Reads.ReadVersionAsync(c, "t/a", version, null, null, ct).ConfigureAwait(false))
                Check.Equal("content of t/a", await UnifiedStorageSuite.DrainAsync(old!.Payload, ct).ConfigureAwait(false), "the version reads");
        }

        private static async Task VersionedHistoryAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/a", "t/s/deep/b", "t/s/c", "keep").ConfigureAwait(false);
            string first = (await stack.Reads.ReadMetadataAsync(c, "t/s/deep/b", ct).ConfigureAwait(false))!.VersionId!;

            // One name through the namespace: it is gone, and its folder stays, as for any file client.
            await stack.Namespace.RemoveAsync(c, "t/s/c", ct).ConfigureAwait(false);
            Check.Equal("deep", await NamesAsync(stack, id, "t/s", ct).ConfigureAwait(false), "a removed name leaves the listing");
            // An object protocol's delete takes the folders it empties along, as without versioning.
            Check.True(await stack.Deletes.DeleteAsync(c, "t/s/deep/b", ct).ConfigureAwait(false), "deleted");
            Check.Equal("a", await NamesAsync(stack, id, "t", ct).ConfigureAwait(false), "the emptied folders are gone");
            Check.Equal("content of t/s/deep/b", await VersionAsync(stack, c, "t/s/deep/b", first, ct).ConfigureAwait(false), "its version is still named by its key");

            // Written again: the folders are back, and the version is one of the same object.
            await UnifiedStorageSuite.WriteAsync(stack, c, "t/s/deep/b", "again", ct).ConfigureAwait(false);
            Check.Equal("deep", await NamesAsync(stack, id, "t/s", ct).ConfigureAwait(false), "the folder is back with what is in it");
            Check.Equal("again", await UnifiedStorageSuite.ReadAllAsync(stack, c, "t/s/deep/b", ct).ConfigureAwait(false), "the new content");
            Check.Equal("content of t/s/deep/b", await VersionAsync(stack, c, "t/s/deep/b", first, ct).ConfigureAwait(false), "and the old version");

            // All of it, then a new folder of the name.
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false);
            Expect(status, JobStateEnum.Completed, 5, 0);
            Check.Equal("keep", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "the tree is gone");
            await FolderAsync(stack, c, "t", ct).ConfigureAwait(false);
            Check.Equal("", await NamesAsync(stack, id, "t", ct).ConfigureAwait(false), "a new folder is empty");
            Check.Equal("content of t/s/deep/b", await VersionAsync(stack, c, "t/s/deep/b", first, ct).ConfigureAwait(false), "a version under it reads");
            ObjectVersionEnumerationResult versions = await stack.Reads.EnumerateVersionsAsync(c, new ObjectVersionEnumerationQuery { Prefix = "t/s/deep/b" }, ct).ConfigureAwait(false);
            Check.Equal(4, versions.Versions.Count, "two versions and two delete markers under its key");

            // Deleting the versions for good leaves nothing.
            await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
            if (stack.Target == TestTargetEnum.Durable)
                Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM entries WHERE container_id = @p0;", ct, id).ConfigureAwait(false)), "no entry is left");
        }

        private static async Task<string> VersionAsync(ServiceStack stack, string container, string key, string version, CancellationToken ct)
        {
            await using (ObjectReadHandle? read = await stack.Reads.ReadVersionAsync(container, key, version, null, null, ct).ConfigureAwait(false))
            {
                return read == null ? "no such version" : await UnifiedStorageSuite.DrainAsync(read.Payload, ct).ConfigureAwait(false);
            }
        }

        private static async Task OpenFileAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/open", "t/other").ConfigureAwait(false);
            long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, id, "t/open", ct).ConfigureAwait(false);
            FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
            Expect(await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false), JobStateEnum.Completed, 3, 0);
            Check.Equal("", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "its name is gone with its folder");
            Check.Equal("content of t/open", System.Text.Encoding.UTF8.GetString((await stack.FileData.ReadAsync(oid, 0, 1024, ct).ConfigureAwait(false)).Data.ToArray()), "the handle reads");
            Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "the close frees it");
        }

        private static async Task NameCaseAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, new ContainerCreateRequest { NameCase = NameCaseEnum.Insensitive }, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "Docs/Report", "Docs/Old/x", "File").ConfigureAwait(false);
            Expect(await stack.Files.DeleteAsync(c, Paths("docs", "DOCS/old", "FILE"), ct).ConfigureAwait(false), JobStateEnum.Completed, 5, 0);
            Check.Equal("", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "all of it went");
            await WriteAsync(stack, c, ct, "DOCS/new").ConfigureAwait(false);
            Check.Equal("DOCS", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "its name is free in any case");
        }

        private static async Task ErrorRetriedAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "t/a", "t/s/b", "u").ConfigureAwait(false);
            int seen = 0;
            stack.Jobs.Checkpoint = (_, point) => point == "files-chunk" && Interlocked.Increment(ref seen) == 3 ? throw new IOException("storage away") : Task.CompletedTask;
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("t", "u"), ct).ConfigureAwait(false);
            Check.Equal(JobStateEnum.Queued, status.State, "it waits for its next attempt");
            Check.True(status.Error != null && status.Error.Contains("storage away", StringComparison.Ordinal), "and says why: " + status.Error);
            Check.True(await TestWait.UntilAsync(async () =>
            {
                await stack.Jobs.RunPendingAsync(JobKinds.FileDelete, ct).ConfigureAwait(false);
                return (await stack.Files.ReadDeleteAsync(c, status.JobId, ct).ConfigureAwait(false)).State == JobStateEnum.Completed;
            }, ct).ConfigureAwait(false), "it completes");
            stack.Jobs.Checkpoint = null;
            Check.Equal(0L, (await stack.Files.ReadDeleteAsync(c, status.JobId, ct).ConfigureAwait(false)).Failed, "with no failure");
            Check.Equal("", await NamesAsync(stack, id, "", ct).ConfigureAwait(false), "all of it went");
        }

        private static async Task OtherJobsAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            string other = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, ct, "a").ConfigureAwait(false);
            FileDeleteStatus status = await stack.Files.DeleteAsync(c, Paths("a"), ct).ConfigureAwait(false);
            await Check.ThrowsAsync<JobNotFoundException>(() => stack.Files.ReadDeleteAsync(other, status.JobId, ct), "another container's delete").ConfigureAwait(false);
            await Check.ThrowsAsync<JobNotFoundException>(() => stack.Files.CancelDeleteAsync(other, status.JobId, ct), "nor stopped").ConfigureAwait(false);
            await Check.ThrowsAsync<JobNotFoundException>(() => stack.Files.ReadDeleteAsync(c, "job_nothing", ct), "no such job").ConfigureAwait(false);
            JobCreateResult job = await stack.Jobs.CreateAsync(new JobCreate { Kind = JobKinds.HistoryPrune, ContainerId = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false) }, ct).ConfigureAwait(false);
            await Check.ThrowsAsync<JobNotFoundException>(() => stack.Files.CancelDeleteAsync(c, job.Job.Id, ct), "a job of another kind").ConfigureAwait(false);
        }

        private static async Task ContainerGoneAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await ContainerAsync(stack, null, ct).ConfigureAwait(false);
            await ManyAsync(stack, c, "t", 600, ct).ConfigureAwait(false);
            int seen = 0;
            string? job = null;
            stack.Jobs.Checkpoint = async (context, point) =>
            {
                if (point != "files-chunk" || Interlocked.Increment(ref seen) != 1) return;
                job = context.Job.Id;
                await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
            };
            await stack.Files.DeleteAsync(c, Paths("t"), ct).ConfigureAwait(false);
            Check.True(await TestWait.UntilAsync(async () =>
            {
                await stack.Jobs.RunPendingAsync(JobKinds.FileDelete, ct).ConfigureAwait(false);
                return (await stack.JobAdmin.ReadAsync(job!, ct).ConfigureAwait(false)).State == JobStateEnum.Completed;
            }, ct).ConfigureAwait(false), "the delete ends");
            stack.Jobs.Checkpoint = null;
        }

        private static void Expect(FileDeleteStatus status, JobStateEnum state, long deleted, long failed)
        {
            string what = String.Join("; ", status.Failures.Select(f => f.Path + ": " + f.Message)) + " " + status.Error;
            Check.Equal(state, status.State, "state (" + what + ")");
            Check.Equal(failed, status.Failed, "failed (" + what + ")");
            Check.Equal(deleted, status.Deleted, "deleted");
        }

        private static async Task<FileDeleteStatus> EndedAsync(ServiceStack stack, string container, FileDeleteStatus status, CancellationToken ct)
        {
            DateTime limit = DateTime.UtcNow + _Wait;
            while (status.State is JobStateEnum.Queued or JobStateEnum.Running && DateTime.UtcNow < limit)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
                status = await stack.Files.ReadDeleteAsync(container, status.JobId, ct).ConfigureAwait(false);
            }
            return status;
        }

        private static FileDeleteRequest Paths(params string[] paths)
        {
            return new FileDeleteRequest { Entries = paths.Select(path => new FileEntryReference { Path = path }).ToList() };
        }

        private static Task<string> ContainerAsync(ServiceStack stack, ContainerCreateRequest? request, CancellationToken ct)
        {
            return UnifiedStorageSuite.NewContainerAsync(stack, request, ct);
        }

        private static async Task WriteAsync(ServiceStack stack, string container, CancellationToken ct, params string[] keys)
        {
            foreach (string key in keys) await UnifiedStorageSuite.WriteAsync(stack, container, key, "content of " + key, ct).ConfigureAwait(false);
        }

        private static Task ManyAsync(ServiceStack stack, string container, string folder, int count, CancellationToken ct)
        {
            return Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (i, token) =>
                await UnifiedStorageSuite.WriteAsync(stack, container, folder + "/f" + i.ToString("D5"), "x", token).ConfigureAwait(false));
        }

        private static Task FolderAsync(ServiceStack stack, string container, string path, CancellationToken ct)
        {
            return stack.Namespace.CreateAsync(container, path, new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct);
        }

        private static async Task<string> NamesAsync(ServiceStack stack, string containerId, string folder, CancellationToken ct)
        {
            return String.Join(", ", (await stack.Db.Namespace!.ReadNamesAsync(containerId, folder, null, null, 0, 100, ct).ConfigureAwait(false)).Select(e => e.Name));
        }

        private static async Task<List<string>> KeysAsync(ServiceStack stack, string container, CancellationToken ct)
        {
            string id = await UnifiedStorageSuite.ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
            return await stack.Db.Namespace!.KeysUnderAsync(id, "", null, 1000, ct).ConfigureAwait(false);
        }

        #endregion
    }
}
