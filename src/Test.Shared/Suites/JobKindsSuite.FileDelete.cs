namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// A delete of a folder with everything in it (FP28) whose controller dies.
    /// </summary>
    public static partial class JobKindsSuite
    {
        #region Private-Methods

        private static List<TestCaseDescriptor> FileDeleteCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach ((string Point, int Occurrence) at in new (string, int)[] { ("files-chunk", 1), ("files-chunk", 2), ("files-chunk", 5), ("files-chunk", 9), ("files-deleted", 1), ("files-deleted", 2), ("files-deleted", 3) })
                cases.Add(Pair("FileDelete-" + at.Point + "-" + at.Occurrence, "Folder delete killed at " + at.Point + " (" + at.Occurrence + "): the other controller deletes the rest and nothing else", (a, b, ct) => FileDeleteKilledAsync(a, b, at.Point, at.Occurrence, ct)));
            return cases;
        }

        private static async Task FileDeleteKilledAsync(Controller a, Controller b, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            string id = await IdOfAsync(a, c, ct).ConfigureAwait(false);
            // Two full steps of files, with folders before, between, and after them.
            List<string> keys = new List<string> { "t/a/1", "t/a/b/2", "t/f0500/in", "t/z/y/x" };
            for (int i = 0; i < 1100; i++) keys.Add("t/f" + i.ToString("D4") + "-");
            await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (key, token) => await PutAsync(a, c, key, "x", token).ConfigureAwait(false)).ConfigureAwait(false);
            foreach (string key in new string[] { "u/keep", "after", "t-keep" }) await PutAsync(a, c, key, "content of " + key, ct).ConfigureAwait(false);

            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<FileDeleteStatus> deleting = a.Stack.Files.DeleteAsync(c, new FileDeleteRequest { Entries = new List<FileEntryReference> { new FileEntryReference { Path = "t" }, new FileEntryReference { Path = "after" } } }, ct);
            await killer.WaitDeadAsync(WaitForeverAsync(deleting, ct), ct).ConfigureAwait(false);
            FileDeleteStatus status = await deleting.ConfigureAwait(false);
            Check.Equal(JobStateEnum.Running, status.State, "the call returns, and the delete is still open");
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);

            status = await b.Stack.Files.ReadDeleteAsync(c, status.JobId, ct).ConfigureAwait(false);
            Check.Equal(0L, status.Failed, "nothing failed");
            // 1104 files, 6 folders, and "after"; what the dead controller did not report is missing from the count.
            Check.True(status.Deleted > 0 && status.Deleted <= 1111, "names counted: " + status.Deleted);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM entries WHERE container_id = @p0 AND name IN ('t', 'after');", ct, id).ConfigureAwait(false), "both entries are gone");
            await PutAsync(b, c, "t/new", "new", ct).ConfigureAwait(false);
            killer.Revive();
            await a.Host.WaitForRunsAsync().WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal("new", await TextAsync(b, c, "t/new", ct).ConfigureAwait(false), "the revived controller does not touch the folder that has the name now");
            foreach (string key in new string[] { "u/keep", "t-keep" }) Check.Equal("content of " + key, await TextAsync(b, c, key, ct).ConfigureAwait(false), key + " stays");
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        // The call returns while its delete goes on, which is not the end of the work.
        private static async Task WaitForeverAsync(Task call, CancellationToken ct)
        {
            await call.ConfigureAwait(false);
            await Task.Delay(_Wait, ct).ConfigureAwait(false);
        }

        #endregion
    }
}
