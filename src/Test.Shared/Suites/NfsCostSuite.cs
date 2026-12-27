namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Protocol.V41.Generated;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// What an NFS request costs in round trips to the database (FP7). OpenNFS asks for an object several times while it answers one
    /// request; each object is read once.
    /// </summary>
    public static class NfsCostSuite
    {
        #region Private-Members

        private const string _SuiteId = "NfsCost";
        private const int _Runs = 40;
        private const int _SettleMs = 20;
        private const int _Names = 100;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable mode only: Memory mode sends no statements).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "File protocols: database round trips of an NFS request",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "RoundTrips", "RoundTrips LOOKUP, GETATTR, SETATTR, create, rename, and READDIR read each object once", RoundTripsAsync),
                    new TestCaseDescriptor(_SuiteId, "SameRequest", "SameRequest A request that changes an object reads it again afterwards", SameRequestAsync)
                });
        }

        #endregion

        #region Private-Methods

        // The least of many: heartbeats and other work of the node are sometimes counted too.
        private static async Task CostAsync(string what, int limit, List<string> over, Func<int, Task> request, CancellationToken ct)
        {
            await request(-1).ConfigureAwait(false);
            int least = Int32.MaxValue;
            for (int run = 0; run < _Runs; run++)
            {
                using (StatementCounter counter = new StatementCounter(true))
                {
                    await request(run).ConfigureAwait(false);
                    least = Math.Min(least, counter.Count);
                }
                await Task.Delay(_SettleMs, ct).ConfigureAwait(false);
            }
            Console.WriteLine("[NfsCost] " + what + ": " + least.ToString(CultureInfo.InvariantCulture) + " round trips");
            if (least > limit) over.Add(what + ": " + least + " round trips, not " + limit);
        }

        private static async Task RoundTripsAsync(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            await using NfsDelegationClient client = await NfsDelegationClient.ConnectAsync(node.NfsPort, ct, backChannel: false).ConfigureAwait(false);
            (nfsstat4 status, byte[] root) = await client.LookupAsync(null, node.ExportName, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, status, "the export");
            Check.True((await mount.MakeDirectoryAsync("list", ct).ConfigureAwait(false)).Ok, "a folder");
            for (int i = 0; i < _Names; i++) Check.True((await mount.CreateFileAsync("list/file" + i.ToString("000", CultureInfo.InvariantCulture), ct).ConfigureAwait(false)).Ok, "a file");
            Check.True((await mount.CreateFileAsync("top.txt", ct).ConfigureAwait(false)).Ok, "a file");
            byte[] docs = (await client.LookupAsync(root, "docs", ct).ConfigureAwait(false)).File;
            byte[] list = (await client.LookupAsync(root, "list", ct).ConfigureAwait(false)).File;
            byte[] top = (await client.LookupAsync(root, "top.txt", ct).ConfigureAwait(false)).File;
            byte[] deep = (await client.LookupAsync(docs, "readme.txt", ct).ConfigureAwait(false)).File;
            byte[] top3 = (await mount.HandleAsync("top.txt", ct).ConfigureAwait(false)).Handle!;
            List<string> over = new List<string>();
            void Ok(nfsstat4 answered) => Check.Equal(nfsstat4.NFS4_OK, answered, "the request");

            await CostAsync("NFSv4.1 LOOKUP in the export's folder", 3, over, async run => Ok((await client.LookupAsync(root, "top.txt", ct).ConfigureAwait(false)).Status), ct).ConfigureAwait(false);
            await CostAsync("NFSv4.1 LOOKUP one folder down", 6, over, async run => Ok((await client.LookupAsync(docs, "readme.txt", ct).ConfigureAwait(false)).Status), ct).ConfigureAwait(false);
            await CostAsync("NFSv4.1 LOOKUP of a missing name", 2, over, async run => Check.Equal(nfsstat4.NFS4ERR_NOENT, (await client.LookupAsync(root, "missing", ct).ConfigureAwait(false)).Status, "a missing name"), ct).ConfigureAwait(false);
            await CostAsync("NFSv4.1 ACCESS and GETATTR", 3, over, async run => Ok(await client.GetAttributesAsync(deep, ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            await CostAsync("NFSv3 LOOKUP", 3, over, async run => Check.True((await mount.Client.Directories.LookupV3Async(mount.RootHandle, "top.txt", ct).ConfigureAwait(false)).IsSuccess, "NFSv3 LOOKUP"), ct).ConfigureAwait(false);
            await CostAsync("NFSv3 GETATTR", 3, over, async run => Check.True((await mount.Client.Files.GetAttributesV3Async(top3, ct).ConfigureAwait(false)).IsSuccess, "NFSv3 GETATTR"), ct).ConfigureAwait(false);
            await CostAsync("NFSv4.1 SETATTR", 27, over, async run => Ok(await client.SetModeAsync(top, (uint)(run % 2 == 0 ? 0x1A4 : 0x180), ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            await CostAsync("NFSv4.1 OPEN that creates", 65, over, async run => Ok((await client.CreateAsync(docs, "made" + run.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false)).Status), ct).ConfigureAwait(false);
            string name = "readme.txt";
            await CostAsync("NFSv4.1 RENAME", 36, over, async run =>
            {
                string next = "renamed" + run.ToString(CultureInfo.InvariantCulture);
                Ok(await client.RenameAsync(docs, name, next, ct).ConfigureAwait(false));
                name = next;
            }, ct).ConfigureAwait(false);
            await CostAsync("NFSv4.1 READDIR of " + _Names + " names with attributes", 7, over, async run =>
            {
                (nfsstat4 listed, int names) = await client.ListAsync(list, ct).ConfigureAwait(false);
                Ok(listed);
                Check.Equal(_Names, names, "names");
            }, ct).ConfigureAwait(false);
            Check.True(over.Count == 0, String.Join(" | ", over));
        }

        private static async Task SameRequestAsync(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            await using NfsDelegationClient client = await NfsDelegationClient.ConnectAsync(node.NfsPort, ct, backChannel: false).ConfigureAwait(false);
            byte[] root = (await client.LookupAsync(null, node.ExportName, ct).ConfigureAwait(false)).File;
            Check.True((await mount.CreateFileAsync("top.txt", ct).ConfigureAwait(false)).Ok, "a file");
            byte[] file = (await client.LookupAsync(root, "top.txt", ct).ConfigureAwait(false)).File;
            foreach (uint mode in new uint[] { 0x180, 0x1A4 })
            {
                (nfsstat4 status, string before, string after) = await client.SetModeBetweenReadsAsync(file, mode, ct).ConfigureAwait(false);
                Check.Equal(nfsstat4.NFS4_OK, status, "GETATTR, SETATTR, GETATTR");
                Check.True(before != after, "the second GETATTR shows the change");
                (nfsstat4 _, string next, string _) = await client.SetModeBetweenReadsAsync(file, mode, ct).ConfigureAwait(false);
                Check.Equal(next, after, "it shows what the next request reads");
            }
        }

        #endregion
    }
}
