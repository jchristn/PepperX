namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Volumes;
    using Touchstone.Core;

    /// <summary>
    /// The journal for small shards. A power failure is played by copying a volume while it is open and destroying, in the copy, every file that was never flushed.
    /// </summary>
    public static class ShardJournalSuite
    {
        private const string _Suite = "ShardJournal";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Journal for small shards", new List<TestCaseDescriptor>
            {
                Case("PowerFailure", "What was confirmed survives the loss of every file that was not flushed, and what was deleted stays deleted", PowerFailureAsync),
                Case("Full", "With both files full a shard is flushed by itself, and a power failure in the middle of the checkpoint loses nothing", FullAsync),
                Case("FlushFails", "A failed flush confirms nothing, makes the volume read-only, and keeps what was confirmed before", FlushFailsAsync),
                Case("Torn", "A batch that was cut short is left out, and a damaged one in the middle is reported", TornAsync),
                Case("DiskReturns", "Shards that were only in memory when the disk went are there when it returns", DiskReturnsAsync),
                Case("Newer", "A newer file with the same ID is not replaced, and a damaged one is", NewerAsync),
                Case("StopWhileBusy", "A stop in the middle of writes loses nothing that was confirmed", StopWhileBusyAsync),
                Case("GivenUp", "Writers that are closed during a flush do not fail the flush of others", GivenUpAsync),
                Case("Clean", "A clean stop leaves nothing to write back, and large shards do not use the journal", CleanAsync)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<string, CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, async (CancellationToken ct) =>
            {
                string root = StorageTestHelper.NewRoot();
                try
                {
                    await run(root, ct).ConfigureAwait(false);
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        private static async Task PowerFailureAsync(string root, CancellationToken ct)
        {
            using (DiskShardVolume volume = await OpenAsync(Path.Combine(root, "a"), Options(), ct).ConfigureAwait(false))
            {
                ConcurrentDictionary<ShardId, byte[]> confirmed = new ConcurrentDictionary<ShardId, byte[]>();
                ConcurrentBag<ShardId> deleted = new ConcurrentBag<ShardId>();
                for (int round = 0; round < 4; round++)
                {
                    int first = round * 1000;
                    await Parallel.ForEachAsync(Enumerable.Range(first, 300), new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (i, token) =>
                    {
                        byte[] body = RandomNumberGenerator.GetBytes(1 + i % 20000);
                        ShardId id = await WriteAsync(volume, "ext_p" + i, body, token).ConfigureAwait(false);
                        if (i % 5 == 0)
                        {
                            Check.True(volume.Delete(id), "delete");
                            deleted.Add(id);
                        }
                        else confirmed[id] = body;
                    }).ConfigureAwait(false);
                    // Notes of deletes are written without anybody waiting for them. One more write comes after them.
                    byte[] last = RandomNumberGenerator.GetBytes(10);
                    confirmed[await WriteAsync(volume, "ext_last" + round, last, ct).ConfigureAwait(false)] = last;

                    string copy = Path.Combine(root, "copy" + round);
                    int destroyed = Crash(volume, copy);
                    Check.True(destroyed > 0, "some files are not flushed yet");
                    using (DiskShardVolume after = await OpenAsync(copy, Options(), ct).ConfigureAwait(false))
                    {
                        Check.Equal(0L, after.ErrorCount, "errors: " + after.HealthReason);
                        foreach (KeyValuePair<ShardId, byte[]> shard in confirmed) Check.True(Read(after, shard.Key)?.AsSpan().SequenceEqual(shard.Value) == true, "round " + round + ", shard " + shard.Key);
                        foreach (ShardId id in deleted) Check.True(Read(after, id) == null, "round " + round + ", deleted shard " + id);
                    }
                }
            }
        }

        private static async Task FullAsync(string root, CancellationToken ct)
        {
            JournalOptions options = Options();
            TaskCompletionSource settle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            options.BeforeSettle = () => settle.Task;
            using (DiskShardVolume volume = await OpenAsync(Path.Combine(root, "a"), options, ct).ConfigureAwait(false))
            {
                Dictionary<ShardId, byte[]> confirmed = new Dictionary<ShardId, byte[]>();
                for (int i = 0; i < 80; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(40000);
                    confirmed[await WriteAsync(volume, "ext_f" + i, body, ct).ConfigureAwait(false)] = body;
                }
                int unsettled = volume.Journal!.Unsettled.Count;
                Check.True(unsettled > 25 && unsettled < 60, "shards in two full files: " + unsettled);
                string copy = Path.Combine(root, "copy");
                Crash(volume, copy);
                using (DiskShardVolume after = await OpenAsync(copy, Options(), ct).ConfigureAwait(false))
                    foreach (KeyValuePair<ShardId, byte[]> shard in confirmed) Check.True(Read(after, shard.Key)?.AsSpan().SequenceEqual(shard.Value) == true, "shard " + shard.Key);

                // Deletes wait for room, and are not lost with it.
                List<ShardId> gone = volume.Journal.Unsettled;
                foreach (ShardId id in gone) volume.Delete(id);
                settle.SetResult();
                byte[] next = RandomNumberGenerator.GetBytes(10);
                for (int i = 0; volume.Journal.Unsettled.Count == 0 && i < 500; i++)
                {
                    confirmed[await WriteAsync(volume, "ext_next" + i, next, ct).ConfigureAwait(false)] = next;
                    await Task.Delay(10, ct).ConfigureAwait(false);
                }
                Check.True(volume.Journal.Unsettled.Count > 0, "the journal takes shards again");
                await Task.Delay(300, ct).ConfigureAwait(false);
                copy = Path.Combine(root, "copy2");
                Crash(volume, copy);
                using (DiskShardVolume after = await OpenAsync(copy, Options(), ct).ConfigureAwait(false))
                {
                    foreach (ShardId id in gone) Check.True(Read(after, id) == null, "deleted shard " + id);
                    foreach (KeyValuePair<ShardId, byte[]> shard in confirmed.Where(shard => !gone.Contains(shard.Key))) Check.True(Read(after, shard.Key)?.AsSpan().SequenceEqual(shard.Value) == true, "shard " + shard.Key);
                }
            }
        }

        private static async Task FlushFailsAsync(string root, CancellationToken ct)
        {
            JournalOptions options = Options();
            int fail = 0;
            options.BeforeFlush = () =>
            {
                if (Volatile.Read(ref fail) == 1) throw new IOException("made up");
            };
            using (DiskShardVolume volume = await OpenAsync(Path.Combine(root, "a"), options, ct).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(500);
                List<ShardId> confirmed = new List<ShardId>();
                for (int i = 0; i < 20; i++) confirmed.Add(await WriteAsync(volume, "ext_ok" + i, body, ct).ConfigureAwait(false));
                Volatile.Write(ref fail, 1);
                StorageNodeErrorEnum? error = null;
                try
                {
                    await WriteAsync(volume, "ext_bad", body, ct).ConfigureAwait(false);
                }
                catch (StorageNodeException e)
                {
                    error = e.Error;
                }
                Check.Equal(StorageNodeErrorEnum.VolumeReadOnly, error, "a failed flush");
                Check.Equal(VolumeHealthEnum.ReadOnly, volume.Health, "health");
                Check.True(Read(volume, new ShardId("ext_bad", 0, 1)) == null, "what was not confirmed is gone");
                Check.False(volume.Journal!.IsActive, "the journal is not used any more");
                string copy = Path.Combine(root, "copy");
                Crash(volume, copy);
                using (DiskShardVolume after = await OpenAsync(copy, Options(), ct).ConfigureAwait(false))
                    foreach (ShardId id in confirmed) Check.True(Read(after, id)?.AsSpan().SequenceEqual(body) == true, "shard " + id);
            }
        }

        private static async Task TornAsync(string root, CancellationToken ct)
        {
            string path = Path.Combine(root, "a");
            byte[] body = RandomNumberGenerator.GetBytes(500);
            using (DiskShardVolume volume = await OpenAsync(path, Options(), ct).ConfigureAwait(false))
            {
                for (int i = 0; i < 10; i++) await WriteAsync(volume, "ext_t" + i, body, ct).ConfigureAwait(false);
                // Written one after another, so that each has a block of its own after the header.
                for (int damaged = 9; damaged >= 4; damaged -= 5)
                {
                    string copy = Path.Combine(root, "copy" + damaged);
                    Crash(volume, copy);
                    using (FileStream journal = new FileStream(Path.Combine(copy, "journal", "0.pxj"), FileMode.Open, FileAccess.Write))
                    {
                        journal.Position = (1 + damaged) * 4096 + 300;
                        journal.Write(new byte[512]);
                    }
                    using (DiskShardVolume after = await OpenAsync(copy, Options(), ct).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 10; i++) Check.Equal(i != damaged, IsWhole(after, new ShardId("ext_t" + i, 0, 1)), "shard " + i + " with batch " + damaged + " damaged");
                        Check.Equal(damaged == 9 ? 0L : 1L, after.ErrorCount, "reported, batch " + damaged);
                    }
                }
            }
        }

        private static async Task DiskReturnsAsync(string root, CancellationToken ct)
        {
            string path = Path.Combine(root, "a");
            using (DiskShardVolume volume = await OpenAsync(path, Options(), ct).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(700);
                List<ShardId> confirmed = new List<ShardId>();
                for (int i = 0; i < 50; i++) confirmed.Add(await WriteAsync(volume, "ext_d" + i, body, ct).ConfigureAwait(false));
                string away = Path.Combine(root, "away");
                Crash(volume, away);
                Directory.Move(path, Path.Combine(root, "old"));
                Check.False(volume.CheckPresence(), "the disk is gone");
                Directory.Move(away, path);
                Check.True(volume.CheckPresence(), "the disk is back");
                Check.Equal(VolumeHealthEnum.Healthy, volume.Health, "health: " + volume.HealthReason);
                foreach (ShardId id in confirmed) Check.True(Read(volume, id)?.AsSpan().SequenceEqual(body) == true, "shard " + id);
                await WriteAsync(volume, "ext_again", body, ct).ConfigureAwait(false);
            }
        }

        private static async Task NewerAsync(string root, CancellationToken ct)
        {
            using (DiskShardVolume volume = await OpenAsync(Path.Combine(root, "a"), Options(), ct).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(600);
                ShardId first = await WriteAsync(volume, "ext_n1", body, ct).ConfigureAwait(false);
                ShardId second = await WriteAsync(volume, "ext_n2", body, ct).ConfigureAwait(false);
                string copy = Path.Combine(root, "copy");
                Crash(volume, copy);
                byte[] other = RandomNumberGenerator.GetBytes(600);
                string elsewhere = Path.Combine(root, "b");
                JournalOptions none = new JournalOptions { IsEnabled = false };
                using (DiskShardVolume source = DiskShardVolume.Open(elsewhere, 0, Label(), none))
                {
                    await WriteAsync(source, "ext_n1", other, ct).ConfigureAwait(false);
                    await WriteAsync(source, "ext_n2", other, ct).ConfigureAwait(false);
                }
                foreach (string file in Directory.GetFiles(Path.Combine(elsewhere, "shards"), "*", SearchOption.AllDirectories))
                {
                    byte[] bytes = File.ReadAllBytes(file);
                    if (file.Contains("ext_n2", StringComparison.Ordinal)) bytes[bytes.Length / 2] ^= 1;
                    string target = Path.Combine(copy, Path.GetRelativePath(elsewhere, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, bytes);
                }
                using (DiskShardVolume after = DiskShardVolume.Open(copy, 0, Label(), none))
                {
                    Check.True(Read(after, first)?.AsSpan().SequenceEqual(other) == true, "the newer file stays");
                    Check.True(Read(after, second)?.AsSpan().SequenceEqual(body) == true, "a damaged file is replaced");
                    Check.True(after.Journal == null, "written back also where the journal is switched off");
                    Check.Equal(0, Directory.GetFiles(Path.Combine(copy, "journal")).Length, "the journal is gone after that");
                }
            }
        }

        private static async Task StopWhileBusyAsync(string root, CancellationToken ct)
        {
            for (int round = 0; round < 10; round++)
            {
                string path = Path.Combine(root, "r" + round);
                ConcurrentDictionary<ShardId, byte[]> confirmed = new ConcurrentDictionary<ShardId, byte[]>();
                DiskShardVolume volume = await OpenAsync(path, Options(), ct).ConfigureAwait(false);
                int stop = 0;
                Task[] writers = Enumerable.Range(0, 12).Select(writer => Task.Run(async () =>
                {
                    for (int i = 0; Volatile.Read(ref stop) == 0; i++)
                    {
                        byte[] body = RandomNumberGenerator.GetBytes(3000);
                        confirmed[await WriteAsync(volume, "ext_s" + writer + "x" + i, body, ct).ConfigureAwait(false)] = body;
                    }
                }, ct)).ToArray();
                await Task.Delay(100 + 20 * round, ct).ConfigureAwait(false);
                ShardJournal journal = volume.Journal!;
                journal.Dispose();
                Volatile.Write(ref stop, 1);
                await Task.WhenAll(writers).ConfigureAwait(false);
                Check.True(confirmed.Count > 20, "shards written: " + confirmed.Count);
                foreach (string file in Directory.GetFiles(Path.Combine(path, "journal")))
                {
                    SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>> batches = new SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>>();
                    JournalFormat.Read(File.ReadAllBytes(file), batches, out bool _);
                    Check.Equal(0, batches.Count, "nothing comes into a journal that was emptied, round " + round);
                }
                volume.Dispose();
                using (DiskShardVolume after = DiskShardVolume.Open(path, 0, Label(), new JournalOptions { IsEnabled = false }))
                    foreach (KeyValuePair<ShardId, byte[]> shard in confirmed) Check.True(Read(after, shard.Key)?.AsSpan().SequenceEqual(shard.Value) == true, "shard " + shard.Key);
            }
        }

        private static async Task CleanAsync(string root, CancellationToken ct)
        {
            string path = Path.Combine(root, "a");
            byte[] small = RandomNumberGenerator.GetBytes(500);
            using (DiskShardVolume volume = await OpenAsync(path, Options(), ct).ConfigureAwait(false))
            {
                await WriteAsync(volume, "ext_large", RandomNumberGenerator.GetBytes(300000), ct).ConfigureAwait(false);
                Check.Equal(0, volume.Journal!.Unsettled.Count, "a large shard");
                await WriteAsync(volume, "ext_small", small, ct).ConfigureAwait(false);
                Check.Equal(1, volume.Journal.Unsettled.Count, "a small shard");
            }
            foreach (string file in Directory.GetFiles(Path.Combine(path, "journal")))
            {
                SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>> batches = new SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>>();
                JournalFormat.Read(File.ReadAllBytes(file), batches, out bool isDamaged);
                Check.Equal(0, batches.Count, "batches after a clean stop in " + file);
                Check.False(isDamaged, "damage in " + file);
            }
            using (DiskShardVolume volume = DiskShardVolume.Open(path, 0, Label(), new JournalOptions { IsEnabled = false }))
            {
                Check.True(Read(volume, new ShardId("ext_small", 0, 1))?.AsSpan().SequenceEqual(small) == true, "the small shard");
                Check.Equal(300000, Read(volume, new ShardId("ext_large", 0, 1))?.Length, "the large shard");
            }
        }

        private static async Task GivenUpAsync(string root, CancellationToken ct)
        {
            using (DiskShardVolume volume = DiskShardVolume.Open(Path.Combine(root, "a"), 0, Label(), new JournalOptions { IsEnabled = false }))
            {
                byte[] body = RandomNumberGenerator.GetBytes(1000);
                await Parallel.ForEachAsync(Enumerable.Range(0, 400), new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (i, token) =>
                {
                    if (i % 2 == 0)
                    {
                        await WriteAsync(volume, "ext_kept" + i, body, token).ConfigureAwait(false);
                        return;
                    }
                    Task<ShardWriteResult> complete;
                    await using (IShardWriter writer = volume.Create(new ShardHead { ExtentId = "ext_left" + i, ContainerId = "ctr_test", ShardIndex = 0, ShardCount = 3, ChunkBytes = 65536, PolicyId = "pol_test" }, false, _ => { }, _ => { }))
                    {
                        await writer.WriteChunkAsync(body, Crc32C.Compute(body), token).ConfigureAwait(false);
                        complete = writer.CompleteAsync(StorageNodeHarness.TrailerOf(body), token);
                        if (i % 4 == 1) await Task.Delay(i % 7, token).ConfigureAwait(false);
                    }
                    await complete.ConfigureAwait(false);
                }).ConfigureAwait(false);
                Check.Equal(0L, volume.ErrorCount, "errors: " + volume.HealthReason);
                for (int i = 0; i < 400; i += 2) Check.True(Read(volume, new ShardId("ext_kept" + i, 0, 1))?.AsSpan().SequenceEqual(body) == true, "shard " + i);
            }
        }

        private static JournalOptions Options()
        {
            return new JournalOptions { IsForced = true, StartAfter = 0, SegmentBytes = 1048576 };
        }

        private static VolumeLabel Label()
        {
            return new VolumeLabel { StorageNodeId = "stn_test", VolumeId = "vol_test", Volumes = new List<string> { "vol_test" } };
        }

        private static async Task<DiskShardVolume> OpenAsync(string path, JournalOptions options, CancellationToken ct)
        {
            DiskShardVolume volume = DiskShardVolume.Open(path, 0, Label(), options);
            for (int i = 0; i < 1000 && volume.Journal?.IsActive == false; i++)
            {
                if (i == 0) volume.Journal.Register(new ShardId("ext_first", 0, 1));
                await Task.Delay(10, ct).ConfigureAwait(false);
            }
            Check.True(volume.Journal?.IsActive == true, "the journal is ready");
            return volume;
        }

        private static async Task<ShardId> WriteAsync(DiskShardVolume volume, string extentId, byte[] body, CancellationToken ct)
        {
            ShardHead head = new ShardHead { ExtentId = extentId, ContainerId = "ctr_test", ShardIndex = 0, ShardCount = 3, ChunkBytes = 65536, PolicyId = "pol_test" };
            await using (IShardWriter writer = volume.Create(head, false, _ => { }, _ => { }))
            {
                for (int offset = 0; offset < body.Length; offset += head.ChunkBytes)
                {
                    ReadOnlyMemory<byte> chunk = body.AsMemory(offset, Math.Min(head.ChunkBytes, body.Length - offset));
                    await writer.WriteChunkAsync(chunk, Crc32C.Compute(chunk.Span), ct).ConfigureAwait(false);
                }
                await writer.CompleteAsync(StorageNodeHarness.TrailerOf(body), ct).ConfigureAwait(false);
            }
            return head.ToId();
        }

        private static bool IsWhole(DiskShardVolume volume, ShardId id)
        {
            try
            {
                return Read(volume, id) != null;
            }
            catch (StorageNodeException e) when (e.Error == StorageNodeErrorEnum.ShardCorrupt)
            {
                return false;
            }
        }

        private static byte[]? Read(DiskShardVolume volume, ShardId id)
        {
            using (ShardContent? content = volume.Open(id, _ => 0, _ => -1))
            {
                if (content == null) return null;
                using (MemoryStream copy = new MemoryStream())
                {
                    content.Body.CopyTo(copy);
                    return copy.ToArray();
                }
            }
        }

        private static int Crash(DiskShardVolume volume, string copy)
        {
            foreach (string directory in Directory.GetDirectories(volume.Path, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(copy, Path.GetRelativePath(volume.Path, directory)));
            foreach (string file in Directory.GetFiles(volume.Path, "*", SearchOption.AllDirectories))
                if (!file.EndsWith(".lock", StringComparison.Ordinal)) File.Copy(file, Path.Combine(copy, Path.GetRelativePath(volume.Path, file)));
            int destroyed = 0;
            foreach (ShardId id in volume.Journal!.Unsettled)
            {
                foreach (string file in Directory.GetFiles(Path.Combine(copy, "shards"), id + StorageNodeConstants.ShardExtension, SearchOption.AllDirectories))
                {
                    // Gone, empty, cut short, or full of zeros: what file systems leave of a file that was not flushed.
                    int length = (int)new FileInfo(file).Length;
                    switch (destroyed++ % 4)
                    {
                        case 0: File.Delete(file); break;
                        case 1: File.WriteAllBytes(file, Array.Empty<byte>()); break;
                        case 2: File.WriteAllBytes(file, File.ReadAllBytes(file).AsSpan(0, length / 2).ToArray()); break;
                        default: File.WriteAllBytes(file, new byte[length]); break;
                    }
                }
            }
            return destroyed;
        }
    }
}
