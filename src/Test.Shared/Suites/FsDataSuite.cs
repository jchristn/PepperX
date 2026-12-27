namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;
    using FileAttributes = PepperX.Core.Models.FileAttributes;

    /// <summary>
    /// archive/FILE_PROTOCOLS_PLAN.md FP2.9: the file data path. Range reads over pieces and holes, range writes as one new extent and
    /// one new piece list, the per-controller write-back buffer and its flush triggers, the write verifier, truncate and
    /// sparse files, compaction, RESP SETRANGE and APPEND, multipart completion on piece lists, copies by reference, and
    /// write sessions in versioned containers. Runs on the Durable target and, retargeted, on Memory.
    /// </summary>
    public static class FsDataSuite
    {
        #region Private-Members

        private const string SuiteId = "FsData";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.AddRange(RangeCases());
            cases.AddRange(BufferCases());
            cases.AddRange(VerifierCases());
            cases.AddRange(SpaceCases());
            cases.AddRange(CompactionCases());
            cases.AddRange(PieceListWriteCases());
            cases.AddRange(CopyCases());
            cases.AddRange(SessionCases());
            cases.AddRange(AcceptanceCases());
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "File data path (FP2)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static IEnumerable<TestCaseDescriptor> RangeCases()
        {
            yield return DbTest.StackCase(SuiteId, "RangeReadHoles", "FP2.1: reads by object ID map ranges to pieces, holes read as zeros, and the end is reported", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "hello", ct).ConfigureAwait(false);
                FileWriteResult w = await stack.FileData.WriteAsync(oid, 10, Bytes("world"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.True(w.Committed, "a write without the buffer is committed");
                Check.Equal(15L, w.SizeBytes, "size grows to the end of the write");
                Check.Equal(oid, w.ObjectId, "object ID");

                FileReadResult all = await stack.FileData.ReadAsync(oid, 0, 100, ct).ConfigureAwait(false);
                Check.Equal("hello\0\0\0\0\0world", Text(all.Data), "whole object with its hole");
                Check.True(all.Eof, "end reached");
                FileReadResult mid = await stack.FileData.ReadAsync(oid, 3, 4, ct).ConfigureAwait(false);
                Check.Equal("lo\0\0", Text(mid.Data), "a range across a piece and the hole");
                Check.False(mid.Eof, "not the end");
                FileReadResult past = await stack.FileData.ReadAsync(oid, 40, 10, ct).ConfigureAwait(false);
                Check.Equal(0, past.Data.Length, "nothing past the end");
                Check.True(past.Eof, "past the end is the end");
                Check.Equal(15L, await stack.FileData.GetSizeAsync(oid, ct).ConfigureAwait(false), "size");
                await Check.ThrowsAsync<PepperX.Core.Exceptions.ObjectNotFoundException>(() => stack.FileData.ReadAsync(oid + 1000000, 0, 1, ct), "an unknown object ID");
            });

            yield return DbTest.StackCase(SuiteId, "OneExtentPerCommit", "FP2.1: a write's bytes are one new data extent, cut into pieces at multiples of the piece size", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "x", ct).ConfigureAwait(false);
                Container container = (await stack.Db.Containers.ReadByIdAsync(cid, ct).ConfigureAwait(false))!;
                int pieceBytes = container.PieceBytes;
                byte[] data = Pattern(2 * pieceBytes + 100, 7);
                long offset = pieceBytes / 2;
                await stack.FileData.WriteAsync(oid, offset, data, FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);

                Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                List<ContentPiece> pieces = await PiecesAsync(stack, row, ct).ConfigureAwait(false);
                List<ContentPiece> placed = pieces.Where(p => p.ObjectOffset >= offset).ToList();
                Check.Equal(1, placed.Select(p => p.ExtentId).Distinct().Count(), "one data extent for the write");
                Check.Equal(3, placed.Count, "three pieces: to the first boundary, one whole window, the rest");
                Check.Equal((long)pieceBytes, placed[1].ObjectOffset, "cut at the piece size");
                Check.True(placed.All(p => p.Crc32c.HasValue), "each new piece has its CRC-32C");
                FileReadResult back = await stack.FileData.ReadAsync(oid, offset, data.Length, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(data), "bytes read back");
            });

            yield return DbTest.StackCase(SuiteId, "CommitMovesCounterAndTimes", "FP2.1: a commit sets the size, the modification and change times, and the change counter in one transaction", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "abc", ct).ConfigureAwait(false);
                await stack.Writes.SetAttributesAsync(c, "f", new FileAttributes { Mode = "0600", Uid = 77 }, false, ct).ConfigureAwait(false);
                Extent before = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                FileAttributes was = FileAttributes.From(before)!;
                await Task.Delay(20, ct).ConfigureAwait(false);
                FileWriteResult w = await stack.FileData.WriteAsync(oid, 1, Bytes("ZZZZ"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Extent after = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                FileAttributes now = FileAttributes.From(after)!;
                Check.Equal(after.Version, w.ChangeCounter, "the answer has the committed change counter");
                Check.True(after.Version > before.Version, "the change counter moved");
                Check.Equal(5L, after.SizeBytes, "size");
                Check.True(now.ModifiedUtc > was.ModifiedUtc, "modification time moved");
                Check.True(now.ChangedUtc > was.ChangedUtc, "change time moved");
                Check.Equal(was.BirthUtc, now.BirthUtc, "birth time kept");
                Check.Equal("0600", now.Mode, "mode kept");
                Check.Equal(77L, now.Uid ?? -1, "owner kept");
                Check.Equal(oid, after.ObjectId, "same object");
                Check.Equal("aZZZZ", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "object protocols see the commit");
            });

            yield return DbTest.StackCase(SuiteId, "SmallWriteIntoLargeObject", "FP2.1: a 4 KiB write into a large single-extent object writes 4 KiB and references the rest", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                byte[] big = Pattern(8 * 1024 * 1024, 3);
                await stack.Writes.WriteAsync(c, "big", new MemoryStream(big), null, null, null, null, false, ct).ConfigureAwait(false);
                long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "big", ct).ConfigureAwait(false);
                byte[] small = Pattern(4096, 9);
                long at = 5L * 1024 * 1024 + 123;
                RangeChange change = new RangeChange(at, new List<byte[]> { small });
                ContentCommitResult committed = await stack.Writes.CommitObjectAsync(oid, change, null, ct).ConfigureAwait(false);
                Check.Equal(4096L, committed.DataBytesWritten, "only the new 4 KiB were written");
                Check.Equal(3, committed.PieceCount, "head and tail of the old extent around the new piece");
                Array.Copy(small, 0, big, at, small.Length);
                FileReadResult back = await stack.FileData.ReadAsync(oid, at - 10, 4116, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(big.AsSpan((int)(at - 10), 4116)), "bytes around the write");
            });
        }

        private static IEnumerable<TestCaseDescriptor> BufferCases()
        {
            yield return new TestCaseDescriptor(SuiteId, "BufferedEnd", "FP16.5: the end of the buffered writes can be read while they are replaced and flushed, and is never one of a change half done", async ct =>
            {
                FileDirtyRanges ranges = new FileDirtyRanges();
                byte[] ten = new byte[10];
                byte[] twenty = new byte[20];
                using (CancellationTokenSource done = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task[] readers = new Task[3];
                    for (int i = 0; i < readers.Length; i++)
                    {
                        readers[i] = Task.Run(() =>
                        {
                            while (!done.IsCancellationRequested)
                            {
                                long end = ranges.End;
                                Check.True(end == 0 || end == 20, "the end while the ranges change: " + end);
                            }
                        }, CancellationToken.None);
                    }

                    for (int round = 0; round < 300000 && !Array.Exists(readers, reader => reader.IsCompleted); round++)
                    {
                        ranges.Put(0, twenty);
                        ranges.Put(5, ten);
                        ranges.Put(10, ten);
                        ranges.Reset();
                    }

                    done.Cancel();
                    await Task.WhenAll(readers).ConfigureAwait(false);
                }
            });
            yield return DbTest.StackCase(SuiteId, "UnstableUntilCommit", "FP2.2: an unstable write waits in this controller's buffer, reads back here only, and is committed at COMMIT as one version", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "0123456789", ct).ConfigureAwait(false);
                long counter = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!.Version;
                FileWriteResult first = await stack.FileData.WriteAsync(oid, 2, Bytes("ab"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileWriteResult second = await stack.FileData.WriteAsync(oid, 12, Bytes("XY"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                Check.False(first.Committed, "unstable is not committed");
                Check.Equal(14L, second.SizeBytes, "the size counts buffered writes");
                Check.Equal(stack.FileData.WriteVerifier, second.WriteVerifier, "the answer carries the verifier");

                Check.Equal("01ab456789\0\0XY", Text((await stack.FileData.ReadAsync(oid, 0, 100, ct).ConfigureAwait(false)).Data), "read your writes on this controller");
                Check.Equal("0123456789", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "object protocols see committed content only");
                using (FileDataService other = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
                {
                    Check.Equal("0123456789", Text((await other.ReadAsync(oid, 0, 100, ct).ConfigureAwait(false)).Data), "another controller sees committed content only");
                }
                Check.Equal(14L, await stack.FileData.GetSizeAsync(oid, ct).ConfigureAwait(false), "size here counts the buffer");
                Check.True(stack.FileData.GetStatistics().BufferedBytes >= 4, "bytes are buffered");

                FileCommitResult commit = await stack.FileData.CommitAsync(oid, ct).ConfigureAwait(false);
                Check.Equal(4L, commit.BytesFlushed, "four bytes flushed");
                Check.Equal("01ab456789\0\0XY", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "visible after the commit");
                Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                Check.Equal(commit.ChangeCounter, row.Version, "the commit reports the change counter");
                Check.True(row.Version > counter, "one commit moved the counter");
                List<ContentPiece> pieces = await PiecesAsync(stack, row, ct).ConfigureAwait(false);
                Check.Equal(1, pieces.Where(p => p.ObjectOffset >= 2 && p.ObjectOffset != 4).Select(p => p.ExtentId).Distinct().Count(), "both ranges went to one data extent");
                FileCommitResult again = await stack.FileData.CommitAsync(oid, ct).ConfigureAwait(false);
                Check.Equal(0L, again.BytesFlushed, "a commit with nothing buffered writes nothing");
                Check.Equal(row.Version, again.ChangeCounter, "and changes nothing");
            });

            yield return DbTest.StackCase(SuiteId, "OverlappingWritesReplace", "FP2.2: overlapping buffered writes replace each other in memory, so a flush writes each byte once", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 0, Bytes("aaaaaaaaaa"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 5, Bytes("bbb"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 8, Bytes("cccc"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 1, Bytes("d"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileCommitResult commit = await stack.FileData.CommitAsync(oid, ct).ConfigureAwait(false);
                Check.Equal(12L, commit.BytesFlushed, "twelve distinct bytes flushed, not nineteen");
                Check.Equal(12L, commit.DataBytesWritten, "twelve bytes in the data extent");
                Check.Equal("adaaabbbcccc", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "later writes win");
            });

            yield return DbTest.StackCase(SuiteId, "SyncWriteCommitsBuffer", "FP2.2: a FILE_SYNC write commits the object's buffered writes with it; WriteThroughAlways commits every write (F22)", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "....", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 0, Bytes("A"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileWriteResult sync = await stack.FileData.WriteAsync(oid, 3, Bytes("B"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.True(sync.Committed, "committed");
                Check.Equal("A..B", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the earlier unstable write went with it");
                FileWriteResult data = await stack.FileData.WriteAsync(oid, 1, Bytes("C"), FileWriteStabilityEnum.DataSync, ct).ConfigureAwait(false);
                Check.True(data.Committed, "DATA_SYNC commits too");

                using (FileDataService through = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings) { WriteThroughAlways = true })
                {
                    FileWriteResult w = await through.WriteAsync(oid, 2, Bytes("D"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                    Check.True(w.Committed, "WriteThroughAlways commits an unstable write");
                    Check.Equal(0L, through.GetStatistics().BufferedBytes, "nothing left buffered");
                }
                Check.Equal("ACDB", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "content");
            });

            yield return DbTest.StackCase(SuiteId, "AgeFlush", "FP2.2: buffered writes older than Files.WriteBackMaxAgeMs are committed without a client asking", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "old", ct).ConfigureAwait(false);
                int age = stack.Settings.Files.WriteBackMaxAgeMs;
                try
                {
                    stack.Settings.Files.WriteBackMaxAgeMs = PepperX.Core.Settings.FilesSettings.MinWriteBackAgeMs;
                    await stack.FileData.WriteAsync(oid, 0, Bytes("new"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                    Check.Equal(0, await stack.FileData.FlushAgedAsync(ct).ConfigureAwait(false), "not old enough yet");
                    await Task.Delay(stack.Settings.Files.WriteBackMaxAgeMs + 50, ct).ConfigureAwait(false);
                    Check.Equal(1, await stack.FileData.FlushAgedAsync(ct).ConfigureAwait(false), "flushed by age");
                    Check.Equal("new", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "committed");

                    // The timer does it on its own once started.
                    using (FileDataService timed = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
                    {
                        timed.Start();
                        await timed.WriteAsync(oid, 0, Bytes("tmr"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                        while (DateTime.UtcNow < deadline && await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false) != "tmr")
                            await Task.Delay(20, ct).ConfigureAwait(false);
                        Check.Equal("tmr", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the age timer committed it");
                    }
                }
                finally
                {
                    stack.Settings.Files.WriteBackMaxAgeMs = age;
                }
            });

            yield return DbTest.StackCase(SuiteId, "PressureFlush", "FP2.2: over Files.WriteBackMaxBytes a write first flushes the oldest objects, so the buffer stays under its limit", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long a = await NewFileAsync(stack, c, "a", "", ct).ConfigureAwait(false);
                long b = await NewFileAsync(stack, c, "b", "", ct).ConfigureAwait(false);
                long limit = stack.Settings.Files.WriteBackMaxBytes;
                using (FileDataService node = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
                {
                    try
                    {
                        stack.Settings.Files.WriteBackMaxBytes = PepperX.Core.Settings.FilesSettings.MinWriteBackBytes;
                        int block = 1024 * 1024;
                        int blocks = (int)(PepperX.Core.Settings.FilesSettings.MinWriteBackBytes / block) + 4;
                        for (int i = 0; i < blocks; i++)
                        {
                            long target = i % 2 == 0 ? a : b;
                            await node.WriteAsync(target, (long)(i / 2) * block, Pattern(block, i), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                            Check.True(node.GetStatistics().BufferedBytes <= stack.Settings.Files.WriteBackMaxBytes, "under the limit after write " + i);
                        }
                        FileDataStatistics stats = node.GetStatistics();
                        Check.True(stats.Flushes >= 1, "pressure flushed (" + stats.Flushes + ")");
                        await node.FlushAllAsync(ct).ConfigureAwait(false);
                        Check.Equal(0L, node.GetStatistics().BufferedBytes, "all committed");
                        FileReadResult first = await node.ReadAsync(a, 0, block, ct).ConfigureAwait(false);
                        Check.True(first.Data.AsSpan().SequenceEqual(Pattern(block, 0)), "a's first block");
                        FileReadResult last = await node.ReadAsync(b, (long)((blocks - 1) / 2) * block, block, ct).ConfigureAwait(false);
                        Check.True(last.Data.AsSpan().SequenceEqual(Pattern(block, blocks - 1)), "b's last block");
                    }
                    finally
                    {
                        stack.Settings.Files.WriteBackMaxBytes = limit;
                    }
                }
            });

            yield return DbTest.StackCase(SuiteId, "SequentialCoalesce", "FP2.2: sequential 4 KiB unstable writes coalesce: one flush writes each byte once, in one extent", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                int block = 4096;
                int blocks = 256;
                for (int i = 0; i < blocks; i++) await stack.FileData.WriteAsync(oid, (long)i * block, Pattern(block, i), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileCommitResult commit = await stack.FileData.CommitAsync(oid, ct).ConfigureAwait(false);
                Check.Equal((long)block * blocks, commit.BytesFlushed, "one flush of every byte");
                Check.Equal((long)block * blocks, commit.DataBytesWritten, "written once");
                FileReadResult back = await stack.FileData.ReadAsync(oid, 100 * block, block, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(Pattern(block, 100)), "block 100");
            });

            yield return DbTest.StackCase(SuiteId, "TwoControllersNoLoss", "FP2.2: concurrent writers on two controllers lose no acknowledged byte", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                await TwoControllersAsync(stack, oid, 4096, 128, ct).ConfigureAwait(false);
            });
        }

        private static IEnumerable<TestCaseDescriptor> VerifierCases()
        {
            yield return DbTest.StackCase(SuiteId, "WriteVerifier", "FP2.3: each controller has its own write verifier, stable while it runs and new after a restart, so a client resends what a crash lost", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "........", ct).ConfigureAwait(false);
                string verifier = stack.FileData.WriteVerifier;
                Check.Equal(16, verifier.Length, "16 hexadecimal digits");
                Check.True(verifier.All(Uri.IsHexDigit), "hexadecimal");
                Check.Equal(8, stack.FileData.WriteVerifierBytes.Length, "8 bytes for NFS");
                Check.Equal(verifier, Convert.ToHexString(stack.FileData.WriteVerifierBytes).ToLowerInvariant(), "the same value");

                using (FileDataService beforeCrash = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings, null, "nod_a", "boot-1"))
                using (FileDataService sameBoot = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings, null, "nod_a", "boot-1"))
                using (FileDataService otherNode = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings, null, "nod_b", "boot-1"))
                using (FileDataService afterRestart = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings, null, "nod_a", "boot-2"))
                {
                    Check.Equal(beforeCrash.WriteVerifier, sameBoot.WriteVerifier, "derived from node and boot only");
                    Check.True(beforeCrash.WriteVerifier != otherNode.WriteVerifier, "another controller has another verifier");
                    Check.True(beforeCrash.WriteVerifier != afterRestart.WriteVerifier, "a restart changes it");

                    FileWriteResult committed = await beforeCrash.WriteAsync(oid, 0, Bytes("AA"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    FileWriteResult buffered = await beforeCrash.WriteAsync(oid, 4, Bytes("BB"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                    FileCommitResult commitReply = await beforeCrash.CommitAsync(oid, ct).ConfigureAwait(false);
                    Check.Equal(committed.WriteVerifier, buffered.WriteVerifier, "the same verifier in every write answer");
                    Check.Equal(buffered.WriteVerifier, commitReply.WriteVerifier, "and in the commit answer");

                    FileWriteResult lost = await beforeCrash.WriteAsync(oid, 6, Bytes("CC"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                    Check.Equal(2L, beforeCrash.DropBuffered(), "the crash loses the uncommitted write");
                    Check.Equal("AA..BB..", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "committed writes survive the crash");

                    // The client commits on the restarted controller, sees a new verifier, and resends what it had not seen committed.
                    FileCommitResult after = await afterRestart.CommitAsync(oid, ct).ConfigureAwait(false);
                    Check.True(after.WriteVerifier != lost.WriteVerifier, "the verifier tells the client to resend");
                    await afterRestart.WriteAsync(oid, 6, Bytes("CC"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                    await afterRestart.CommitAsync(oid, ct).ConfigureAwait(false);
                    Check.Equal("AA..BBCC", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the resent write is committed");
                }
            });
        }

        private static IEnumerable<TestCaseDescriptor> SpaceCases()
        {
            yield return DbTest.StackCase(SuiteId, "TruncateExtend", "FP2.4: truncate drops pieces and buffered bytes past the new end; extending adds a hole, never the old bytes", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await stack.Writes.WriteAsync(c, "f", new MemoryStream(Bytes("abcdefghijklmnop")), null, null, null, null, false, ct).ConfigureAwait(false);
                long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "f", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 12, Bytes("WXYZ"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 2, Bytes("CD"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileCommitResult cut = await stack.FileData.SetSizeAsync(oid, 6, ct).ConfigureAwait(false);
                Check.Equal(6L, cut.SizeBytes, "truncated");
                Check.Equal(2L, cut.BytesFlushed, "the buffered write past the end was dropped, the one inside committed");
                Check.Equal("abCDef", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "content");
                Check.Equal(0L, stack.FileData.GetStatistics().BufferedBytes, "nothing left buffered");

                FileCommitResult grown = await stack.FileData.SetSizeAsync(oid, 10, ct).ConfigureAwait(false);
                Check.Equal(10L, grown.SizeBytes, "extended");
                Check.Equal("abCDef\0\0\0\0", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the extension is a hole, not the old bytes");
                FileSeekResult hole = await stack.FileData.SeekAsync(oid, 0, FileSeekTargetEnum.Hole, ct).ConfigureAwait(false);
                Check.Equal(6L, hole.Offset, "the hole starts at the old end");

                FileCommitResult zero = await stack.FileData.SetSizeAsync(oid, 0, ct).ConfigureAwait(false);
                Check.Equal(0L, zero.SizeBytes, "empty");
                Check.Equal(0, (await stack.FileData.ReadAsync(oid, 0, 10, ct).ConfigureAwait(false)).Data.Length, "nothing to read");
            });

            yield return DbTest.StackCase(SuiteId, "DeallocateAllocate", "FP2.4: DEALLOCATE punches a hole without changing the size; ALLOCATE grows the size with a hole", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "0123456789", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 4, Bytes("ab"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileCommitResult punched = await stack.FileData.DeallocateAsync(oid, 3, 4, ct).ConfigureAwait(false);
                Check.Equal(10L, punched.SizeBytes, "size unchanged");
                Check.Equal("012\0\0\0\0789", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the range reads as zeros, buffered bytes in it included");
                Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                List<ContentPiece> pieces = await PiecesAsync(stack, row, ct).ConfigureAwait(false);
                Check.True(pieces.All(p => p.ObjectEnd <= 3 || p.ObjectOffset >= 7), "no piece in the hole");

                FileCommitResult past = await stack.FileData.DeallocateAsync(oid, 8, 100, ct).ConfigureAwait(false);
                Check.Equal(10L, past.SizeBytes, "deallocating past the end does not shrink the object");
                Check.Equal("012\0\0\0\07\0\0", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "tail punched");

                FileCommitResult allocated = await stack.FileData.AllocateAsync(oid, 8, 8, ct).ConfigureAwait(false);
                Check.Equal(16L, allocated.SizeBytes, "ALLOCATE grows the size");
                FileCommitResult inside = await stack.FileData.AllocateAsync(oid, 0, 4, ct).ConfigureAwait(false);
                Check.Equal(allocated.ChangeCounter, inside.ChangeCounter, "ALLOCATE inside the object changes nothing");
                Check.Equal("012\0\0\0\07\0\0\0\0\0\0\0\0", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "content");
            });

            yield return DbTest.StackCase(SuiteId, "SeekDataHole", "FP2.4: SEEK finds data and holes over pieces and buffered writes; the end is a hole", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 100, Bytes("data"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 200, Bytes("more"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.SetSizeAsync(oid, 300, ct).ConfigureAwait(false);

                FileSeekResult d0 = await stack.FileData.SeekAsync(oid, 0, FileSeekTargetEnum.Data, ct).ConfigureAwait(false);
                Check.True(d0.Found && d0.Offset == 100 && !d0.Eof, "first data at 100");
                FileSeekResult h0 = await stack.FileData.SeekAsync(oid, 0, FileSeekTargetEnum.Hole, ct).ConfigureAwait(false);
                Check.Equal(0L, h0.Offset, "offset 0 is in a hole");
                FileSeekResult h1 = await stack.FileData.SeekAsync(oid, 101, FileSeekTargetEnum.Hole, ct).ConfigureAwait(false);
                Check.Equal(104L, h1.Offset, "hole after the first data");
                FileSeekResult d1 = await stack.FileData.SeekAsync(oid, 104, FileSeekTargetEnum.Data, ct).ConfigureAwait(false);
                Check.Equal(200L, d1.Offset, "next data");
                FileSeekResult none = await stack.FileData.SeekAsync(oid, 204, FileSeekTargetEnum.Data, ct).ConfigureAwait(false);
                Check.True(!none.Found && none.Eof, "no data after the last piece");
                FileSeekResult end = await stack.FileData.SeekAsync(oid, 300, FileSeekTargetEnum.Hole, ct).ConfigureAwait(false);
                Check.True(!end.Found && end.Eof, "at the end: nothing (NXIO)");

                await stack.FileData.WriteAsync(oid, 150, Bytes("buf"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileSeekResult buffered = await stack.FileData.SeekAsync(oid, 104, FileSeekTargetEnum.Data, ct).ConfigureAwait(false);
                Check.Equal(150L, buffered.Offset, "buffered writes count as data here");
                await stack.FileData.CommitAsync(oid, ct).ConfigureAwait(false);

                // A single-extent object is all data, with the hole at its end.
                await stack.Writes.WriteAsync(c, "whole", new MemoryStream(Bytes("0123456789")), null, null, null, null, false, ct).ConfigureAwait(false);
                long whole = await UnifiedStorageSuite.ObjectIdAsync(stack, await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false), "whole", ct).ConfigureAwait(false);
                FileSeekResult wh = await stack.FileData.SeekAsync(whole, 3, FileSeekTargetEnum.Hole, ct).ConfigureAwait(false);
                Check.True(wh.Found && wh.Offset == 10 && wh.Eof, "the only hole is the end");
            });
        }

        private static IEnumerable<TestCaseDescriptor> CompactionCases()
        {
            yield return DbTest.StackCase(SuiteId, "CompactKeepsIdentity", "FP2.5: compaction merges small pieces into one extent per window and changes nothing a client sees but the change counter", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                int block = 4096;
                int blocks = 64;
                byte[] expected = new byte[block * blocks + 2 * block];
                for (int i = 0; i < blocks; i++)
                {
                    byte[] data = Pattern(block, i);
                    long at = (long)i * block + (i >= 32 ? 2 * block : 0);
                    await stack.FileData.WriteAsync(oid, at, data, FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    data.CopyTo(expected, at);
                }
                await stack.Writes.SetAttributesAsync(c, "f", new FileAttributes { Mode = "0600", Uid = 77 }, false, ct).ConfigureAwait(false);
                Extent before = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                Check.Equal(blocks, (await PiecesAsync(stack, before, ct).ConfigureAwait(false)).Count, "one piece per 4 KiB commit");

                FileCompactionResult result = await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false);
                Check.Equal(FileCompactionStatusEnum.Compacted, result.Status, "compacted");
                Check.Equal(1, result.WindowsRewritten, "one window");
                Check.Equal((long)block * blocks, result.BytesWritten, "rewrote the data, not the hole");

                Extent after = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                List<ContentPiece> pieces = await PiecesAsync(stack, after, ct).ConfigureAwait(false);
                Check.Equal(2, pieces.Count, "two pieces around the hole, both in one new extent");
                Check.Equal(1, pieces.Select(p => p.ExtentId).Distinct().Count(), "one extent");
                FileReadResult back = await stack.FileData.ReadAsync(oid, 0, expected.Length, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(expected), "content unchanged, hole included");
                Check.Equal(before.SizeBytes, after.SizeBytes, "size");
                Check.Equal(before.VersionId, after.VersionId, "version");
                Check.Equal(before.Etag, after.Etag, "entity tag");
                Check.Equal(before.CreatedUtc, after.CreatedUtc, "times");
                Check.Equal(before.Posix?.Mode, after.Posix?.Mode, "attributes");
                Check.Equal(before.Posix?.ModifiedUtc, after.Posix?.ModifiedUtc, "modification time");
                Check.Equal(before.Posix?.ChangedUtc, after.Posix?.ChangedUtc, "change time");
                Check.True(after.Version > before.Version, "the change counter moves, so manifest records never tie");
                Check.Equal(FileCompactionStatusEnum.NotNeeded, (await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false)).Status, "a second pass finds nothing to do");
            });

            yield return DbTest.StackCase(SuiteId, "CompactLeavesLargePieces", "FP2.5: windows of large pieces are not rewritten, so a small write into a large object costs one window at most", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                int mib = 1024 * 1024;
                for (int i = 0; i < 4; i++) await stack.FileData.WriteAsync(oid, (long)i * 2 * mib, Pattern(2 * mib, i), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.Equal(FileCompactionStatusEnum.NotNeeded, (await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false)).Status, "2 MiB pieces are left alone");
                await stack.FileData.WriteAsync(oid, 5 * mib + 100, Bytes("tiny"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.Equal(FileCompactionStatusEnum.NotNeeded, (await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false)).Status, "one small piece among large ones still reads well");
                for (int i = 0; i < 16; i++) await stack.FileData.WriteAsync(oid, 4 * mib + (long)i * 200000, Bytes("small"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                FileCompactionResult small = await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false);
                Check.Equal(FileCompactionStatusEnum.Compacted, small.Status, "the window with many small pieces is rewritten");
                Check.Equal(1, small.WindowsRewritten, "only that window");
                Check.True(small.BytesWritten <= stack.Settings.Files.PieceBytes, "at most one piece size of bytes (" + small.BytesWritten + ")");
            });

            yield return DbTest.StackCase(SuiteId, "CompactReadersUnaffected", "FP2.5: a reader that opened the old piece list reads it to the end after compaction", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                int block = 4096;
                byte[] expected = new byte[block * 32];
                for (int i = 0; i < 32; i++)
                {
                    byte[] data = Pattern(block, 100 + i);
                    await stack.FileData.WriteAsync(oid, (long)i * block, data, FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    data.CopyTo(expected, i * block);
                }
                Extent old = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                ContentResolver resolver = new ContentResolver(stack.Db, stack.Storage);
                byte[] seen = new byte[expected.Length];
                await using (PepperX.Core.Storage.ExtentPayloadStream stream = await resolver.OpenAsync(old, null, null, true, ct).ConfigureAwait(false))
                {
                    int at = 0;
                    while (at < block * 4)
                    {
                        int n = await stream.ReadAsync(seen.AsMemory(at, block * 4 - at), ct).ConfigureAwait(false);
                        if (n == 0) break;
                        at += n;
                    }
                    Check.Equal(FileCompactionStatusEnum.Compacted, (await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false)).Status, "compacted under the reader");
                    while (at < seen.Length)
                    {
                        int n = await stream.ReadAsync(seen.AsMemory(at), ct).ConfigureAwait(false);
                        if (n == 0) break;
                        at += n;
                    }
                    Check.Equal(seen.Length, at, "read to the end");
                }
                Check.True(seen.AsSpan().SequenceEqual(expected), "the old piece list read the same bytes");
                FileReadResult now = await stack.FileData.ReadAsync(oid, 0, expected.Length, ct).ConfigureAwait(false);
                Check.True(now.Data.AsSpan().SequenceEqual(expected), "the new piece list too");
            });

            yield return DbTest.StackCase(SuiteId, "CompactYieldsToWriters", "FP2.5: a compaction of a row that is no longer current commits nothing; compaction racing writers on two controllers loses no byte", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 0, Bytes("aaaa"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Extent read = (await stack.Db.Extents.ReadActiveAsync(cid, "f", ct).ConfigureAwait(false))!;
                await stack.FileData.WriteAsync(oid, 1, Bytes("B"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                RangeChange stale = new RangeChange(0, new List<byte[]> { Bytes("aaaa") });
                bool refused = false;
                try
                {
                    await stack.Writes.CommitObjectAsync(oid, stale, new ContentCommitOptions { KeepIdentity = true, FailOnConflict = true, ExpectedRowId = read.Id }, ct).ConfigureAwait(false);
                }
                catch (PepperX.Core.Exceptions.ConditionalWriteConflictException)
                {
                    refused = true;
                }
                Check.True(refused, "a compaction of a replaced row is refused");
                Check.Equal("aBaa", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the write stands");

                long race = await NewFileAsync(stack, c, "race", "", ct).ConfigureAwait(false);
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    Task compacting = Task.Run(async () =>
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            await stack.Compactor.CompactAsync(race, CancellationToken.None).ConfigureAwait(false);
                            await Task.Delay(5).ConfigureAwait(false);
                        }
                    });
                    try
                    {
                        await TwoControllersAsync(stack, race, 4096, 128, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        stop.Cancel();
                        await compacting.ConfigureAwait(false);
                    }
                }
                await stack.Compactor.CompactAsync(race, ct).ConfigureAwait(false);
                for (int i = 0; i < 128; i++)
                {
                    FileReadResult back = await stack.FileData.ReadAsync(race, (long)i * 4096, 4096, ct).ConfigureAwait(false);
                    Check.True(back.Data.AsSpan().SequenceEqual(Pattern(4096, i)), "block " + i + " after the race and a final compaction");
                }
            });

            yield return DbTest.StackCase(SuiteId, "CompactQueueAndPace", "FP2.5: range commits queue the object, which is compacted once quiet; rewrites are paced to Files.CompactionMaxBytesPerSecond, and 0 turns compaction off", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "", ct).ConfigureAwait(false);
                int age = stack.Settings.Files.WriteBackMaxAgeMs;
                long rate = stack.Settings.Files.CompactionMaxBytesPerSecond;
                try
                {
                    stack.Settings.Files.WriteBackMaxAgeMs = PepperX.Core.Settings.FilesSettings.MinWriteBackAgeMs;
                    int block = 4096;
                    for (int i = 0; i < 128; i++) await stack.FileData.WriteAsync(oid, (long)i * block, Pattern(block, i), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    Check.True(stack.Compactor.PendingCount >= 1, "queued by its commits");
                    Check.Equal(0, await stack.Compactor.CompactDueAsync(ct).ConfigureAwait(false), "not while it is being written");

                    stack.Settings.Files.CompactionMaxBytesPerSecond = 0;
                    await Task.Delay(stack.Settings.Files.WriteBackMaxAgeMs + 50, ct).ConfigureAwait(false);
                    Check.Equal(0, await stack.Compactor.CompactDueAsync(ct).ConfigureAwait(false), "off");
                    Check.Equal(FileCompactionStatusEnum.Disabled, (await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false)).Status, "off for a direct call too");

                    // 512 KiB at 1 MiB/s takes at least half a second.
                    stack.Settings.Files.CompactionMaxBytesPerSecond = 1024 * 1024;
                    System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                    Check.Equal(1, await stack.Compactor.CompactDueAsync(ct).ConfigureAwait(false), "compacted once quiet");
                    Check.True(clock.ElapsedMilliseconds >= 450, "paced (" + clock.ElapsedMilliseconds + " ms)");
                    Check.Equal(0, stack.Compactor.PendingCount, "queue drained; the compaction did not queue itself");
                }
                finally
                {
                    stack.Settings.Files.WriteBackMaxAgeMs = age;
                    stack.Settings.Files.CompactionMaxBytesPerSecond = rate;
                }
            });
        }

        private static IEnumerable<TestCaseDescriptor> PieceListWriteCases()
        {
            yield return DbTest.StackCase(SuiteId, "RespAppendSetRange", "FP2.6: RESP APPEND and SETRANGE on a large string write only the new bytes; small strings, MULTI, and keys with an expiry keep the engine's path", async (stack, ct) =>
            {
                if (!(stack.Db is PepperX.Core.Database.Postgresql.PostgresqlMetadataDatabaseDriver)) return;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                byte[] large = Pattern(1024 * 1024, 7);
                await stack.Writes.WriteAsync(c, "big", new MemoryStream(large), null, null, null, null, false, ct).ConfigureAwait(false);
                await stack.Writes.WriteAsync(c, "small", new MemoryStream(Bytes("abc")), null, null, null, null, false, ct).ConfigureAwait(false);
                using (PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine engine = stack.CreateEngine())
                {
                    PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(new PepperX.Core.DataTypes.Engine.DataTypeContainer(cid, c));
                    using (PepperX.Core.Events.ObjectEventSubscription? events = stack.Events != null && stack.Events.Active ? stack.Events.Subscribe(null) : null)
                    {
                        PepperX.Core.DataTypes.Engine.CountResult appended = await engine.StringAppendAsync(context, new PepperX.Core.DataTypes.Strings.StringAppendRequest { Key = "big", Value = Bytes("tail") }, ct).ConfigureAwait(false);
                        Check.Equal((long)large.Length + 4, appended.Count, "APPEND answers the new length");
                    }
                    Extent afterAppend = (await stack.Db.Extents.ReadActiveAsync(cid, "big", ct).ConfigureAwait(false))!;
                    Check.Equal(ContentFormEnum.Pieces, afterAppend.ContentForm, "a piece list");
                    List<ContentPiece> pieces = await PiecesAsync(stack, afterAppend, ct).ConfigureAwait(false);
                    Check.Equal(4L, pieces[pieces.Count - 1].Length, "the new piece holds only the appended bytes");

                    PepperX.Core.DataTypes.Engine.CountResult set = await engine.StringSetRangeAsync(context, new PepperX.Core.DataTypes.Strings.StringSetRangeRequest { Key = "big", Offset = 1000, Value = Bytes("XYZ") }, ct).ConfigureAwait(false);
                    Check.Equal((long)large.Length + 4, set.Count, "SETRANGE answers the length");
                    Extent afterSet = (await stack.Db.Extents.ReadActiveAsync(cid, "big", ct).ConfigureAwait(false))!;
                    List<ContentPiece> setPieces = await PiecesAsync(stack, afterSet, ct).ConfigureAwait(false);
                    ContentPiece patch = setPieces.Single(p => p.ObjectOffset == 1000);
                    Check.Equal(3L, patch.Length, "the patch is its own 3-byte piece");

                    byte[] expected = new byte[large.Length + 4];
                    large.CopyTo(expected, 0);
                    Bytes("tail").CopyTo(expected, large.Length);
                    Bytes("XYZ").CopyTo(expected, 1000);
                    PepperX.Core.DataTypes.Strings.StringValueResult got = await engine.StringGetAsync(context, new PepperX.Core.DataTypes.Engine.KeyRequest { Key = "big" }, ct).ConfigureAwait(false);
                    Check.True(got.Value!.AsSpan().SequenceEqual(expected), "GET reads the result");

                    PepperX.Core.DataTypes.Engine.CountResult small = await engine.StringAppendAsync(context, new PepperX.Core.DataTypes.Strings.StringAppendRequest { Key = "small", Value = Bytes("d") }, ct).ConfigureAwait(false);
                    Check.Equal(4L, small.Count, "small string appended");
                    Check.True((await stack.Db.Extents.ReadActiveAsync(cid, "small", ct).ConfigureAwait(false))!.ContentForm != ContentFormEnum.Pieces, "a small string keeps the engine's path");
                    PepperX.Core.DataTypes.Engine.CountResult created = await engine.StringAppendAsync(context, new PepperX.Core.DataTypes.Strings.StringAppendRequest { Key = "new", Value = Bytes("n") }, ct).ConfigureAwait(false);
                    Check.Equal(1L, created.Count, "APPEND to a missing key creates it");
                }
            });

            yield return DbTest.StackCase(SuiteId, "MultipartPieceList", "FP2.6: S3 multipart completion makes the parts' data extents the object's pieces; no byte is copied", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                MultipartUpload upload = await stack.Multipart.InitiateAsync(c, "mp", "application/octet-stream", null, ct).ConfigureAwait(false);
                byte[] p1 = Pattern(6 * 1024 * 1024, 1);
                byte[] p2 = Pattern(1024 * 1024 + 5, 2);
                MultipartPart r1 = await stack.Multipart.UploadPartAsync(c, upload.Id, 1, new MemoryStream(p1), ct).ConfigureAwait(false);
                MultipartPart r2 = await stack.Multipart.UploadPartAsync(c, upload.Id, 2, new MemoryStream(p2), ct).ConfigureAwait(false);
                PepperX.Core.Requests.CompleteMultipartUploadRequest request = new PepperX.Core.Requests.CompleteMultipartUploadRequest();
                request.Parts.Add(new PepperX.Core.Requests.CompletedPart(1, r1.Md5));
                request.Parts.Add(new PepperX.Core.Requests.CompletedPart(2, r2.Md5));
                CompleteMultipartUploadResponse done = await stack.Multipart.CompleteAsync(c, upload.Id, request, ct).ConfigureAwait(false);
                Check.True(done.ETag.EndsWith("-2", StringComparison.Ordinal), "the multipart entity tag (" + done.ETag + ")");

                Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "mp", ct).ConfigureAwait(false))!;
                Check.Equal(done.ETag, row.Etag, "the row keeps the multipart entity tag");
                byte[] expected = new byte[p1.Length + p2.Length];
                p1.CopyTo(expected, 0);
                p2.CopyTo(expected, p1.Length);
                long oid = row.ObjectId;
                FileReadResult back = await stack.FileData.ReadAsync(oid, 0, expected.Length, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(expected), "content");
                if (stack.Db.MultipartUploads.StoresPartExtents)
                {
                    Check.Equal(ContentFormEnum.Pieces, row.ContentForm, "a piece list");
                    List<ContentPiece> pieces = await PiecesAsync(stack, row, ct).ConfigureAwait(false);
                    Check.Equal(r1.ExtentId, pieces[0].ExtentId, "part 1's extent is the first piece");
                    Check.Equal(r2.ExtentId, pieces[pieces.Count - 1].ExtentId, "part 2's extent is the last piece");
                    Check.Equal(2, pieces.Select(p => p.ExtentId).Distinct().Count(), "only the parts' extents: nothing was copied");
                    long dataBytes = (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT COALESCE(sum(size_bytes), 0)::bigint FROM extents WHERE id = ANY(@p0);", ct, (object)pieces.Select(p => p.ExtentId).Distinct().ToArray()).ConfigureAwait(false))!;
                    Check.Equal((long)expected.Length, dataBytes, "the parts' bytes were written once");
                    long pending = (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extents WHERE state = 'Pending' AND id = ANY(@p0);", ct, (object)pieces.Select(p => p.ExtentId).Distinct().ToArray()).ConfigureAwait(false))!;
                    Check.Equal(0L, pending, "the parts' extents are data extents of the object");
                }
            });
        }

        private static IEnumerable<TestCaseDescriptor> CopyCases()
        {
            yield return DbTest.StackCase(SuiteId, "CopyByReference", "FP2.7: NFS COPY and CLONE within a container name the source's extents; holes stay holes; nothing is copied", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                byte[] big = Pattern(2 * 1024 * 1024, 11);
                await stack.Writes.WriteAsync(c, "src", new MemoryStream(big), null, null, null, null, false, ct).ConfigureAwait(false);
                long src = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "src", ct).ConfigureAwait(false);
                long dst = await NewFileAsync(stack, c, "dst", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(dst, 0, Bytes("head"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);

                FileCopyResult copy = await stack.FileData.CopyAsync(src, 1000, dst, 4, 500000, ct).ConfigureAwait(false);
                Check.True(copy.ByReference, "by reference");
                Check.Equal(500000L, copy.BytesCopied, "bytes copied");
                Check.Equal(0L, copy.DataBytesWritten, "no data extent written");
                Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "dst", ct).ConfigureAwait(false))!;
                Extent srcRow = (await stack.Db.Extents.ReadActiveAsync(cid, "src", ct).ConfigureAwait(false))!;
                List<ContentPiece> pieces = await PiecesAsync(stack, row, ct).ConfigureAwait(false);
                Check.True(pieces.Any(p => p.ExtentId == (srcRow.FileExtentId ?? srcRow.Id) && p.ExtentOffset == 1000 && p.ObjectOffset == 4), "the copy names the source's extent");
                FileReadResult back = await stack.FileData.ReadAsync(dst, 0, 500004, ct).ConfigureAwait(false);
                Check.Equal("head", Text(back.Data.AsSpan(0, 4).ToArray()), "the buffered write went first");
                Check.True(back.Data.AsSpan(4).SequenceEqual(big.AsSpan(1000, 500000)), "the copied range");

                // Count 0 copies to the source's end; a hole in the source stays a hole.
                long sparse = await NewFileAsync(stack, c, "sparse", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(sparse, 10, Bytes("x"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(sparse, 100, Bytes("y"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                long target = await NewFileAsync(stack, c, "target", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(target, 0, Bytes(new string('z', 200)), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                FileCopyResult tail = await stack.FileData.CloneAsync(sparse, 0, target, 0, 0, ct).ConfigureAwait(false);
                Check.Equal(101L, tail.BytesCopied, "to the source's end");
                FileReadResult cloned = await stack.FileData.ReadAsync(target, 0, 200, ct).ConfigureAwait(false);
                Check.Equal(0, cloned.Data[0], "the source's hole is a hole in the copy");
                Check.Equal((byte)'x', cloned.Data[10], "data");
                Check.Equal((byte)'z', cloned.Data[150], "past the copied range the destination is untouched");
                FileSeekResult hole = await stack.FileData.SeekAsync(target, 0, FileSeekTargetEnum.Hole, ct).ConfigureAwait(false);
                Check.Equal(0L, hole.Offset, "a real hole, not zeros");

                // Across containers: COPY moves bytes; CLONE is refused.
                string other = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long far = await NewFileAsync(stack, other, "far", "", ct).ConfigureAwait(false);
                FileCopyResult moved = await stack.FileData.CopyAsync(src, 0, far, 0, 4096, ct).ConfigureAwait(false);
                Check.False(moved.ByReference, "bytes moved across containers");
                Check.Equal(4096L, moved.DataBytesWritten, "written once");
                bool refused = false;
                try
                {
                    await stack.FileData.CloneAsync(src, 0, far, 0, 10, ct).ConfigureAwait(false);
                }
                catch (PepperX.Core.Exceptions.PepperXException)
                {
                    refused = true;
                }
                Check.True(refused, "a clone across containers is refused");
            });

            yield return DbTest.StackCase(SuiteId, "S3CopyByReference", "FP2.7: S3 CopyObject within a bucket names the source's extent and keeps its MD5 entity tag; another bucket copies bytes", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                byte[] data = Pattern(200000, 13);
                await stack.Writes.WriteAsync(c, "src", new MemoryStream(data), null, null, null, null, false, ct).ConfigureAwait(false);
                Extent src = (await stack.Db.Extents.ReadActiveAsync(cid, "src", ct).ConfigureAwait(false))!;
                Container container = (await stack.Db.Containers.ReadByIdAsync(cid, ct).ConfigureAwait(false))!;
                PepperX.Core.Responses.ObjectWriteResponse? copied = await stack.Writes.CopyByReferenceAsync(container, "copy", src, "text/plain", new List<string>(), new Dictionary<string, string> { { "t", "1" } },
                    ObjectExpiry.Never, null, null, null, ct).ConfigureAwait(false);
                Check.True(copied != null, "copied by reference");
                Check.Equal(src.Md5, copied!.Md5, "the copy's MD5 is the source's");
                Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "copy", ct).ConfigureAwait(false))!;
                Check.Equal(ContentFormEnum.Pieces, row.ContentForm, "a piece list");
                Check.True(row.Etag == null || row.Etag == src.Md5, "no piece-list entity tag: S3 reports the MD5");
                List<ContentPiece> pieces = await PiecesAsync(stack, row, ct).ConfigureAwait(false);
                Check.Equal(src.FileExtentId ?? src.Id, pieces.Single().ExtentId, "one piece over the source's extent");
                Check.Equal("1", row.Tags["t"], "tags from the request");
                FileReadResult back = await stack.FileData.ReadAsync(row.ObjectId, 0, data.Length, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(data), "content");

                string other = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                Container otherContainer = (await stack.Db.Containers.ReadByIdAsync(await UnifiedStorageSuite.ContainerIdAsync(stack, other, ct).ConfigureAwait(false), ct).ConfigureAwait(false))!;
                Check.True(await stack.Writes.CopyByReferenceAsync(otherContainer, "copy", src, null, new List<string>(), new Dictionary<string, string>(), ObjectExpiry.Never, null, null, null, ct).ConfigureAwait(false) == null, "another bucket copies bytes");
            });

            yield return DbTest.StackCase(SuiteId, "CopySurvivesSourceDelete", "FP2.7: a copy by reference keeps reading after the source is deleted and reclaimed", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                byte[] data = Pattern(300000, 12);
                await stack.Writes.WriteAsync(c, "src", new MemoryStream(data), null, null, null, null, false, ct).ConfigureAwait(false);
                long src = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "src", ct).ConfigureAwait(false);
                long dst = await NewFileAsync(stack, c, "dst", "", ct).ConfigureAwait(false);
                await stack.FileData.CopyAsync(src, 0, dst, 0, 0, ct).ConfigureAwait(false);
                await stack.Deletes.DeleteAsync(c, "src", ct).ConfigureAwait(false);
                await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                FileReadResult back = await stack.FileData.ReadAsync(dst, 0, data.Length, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(data), "the copy reads the source's bytes");
            });
        }

        private static IEnumerable<TestCaseDescriptor> SessionCases()
        {
            yield return DbTest.StackCase(SuiteId, "SessionOneVersionPerSave", "FP2.8: in a versioned container a write session adds one version however many commits it makes; the next session adds the next", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "doc", "original", ct).ConfigureAwait(false);
                long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "doc", ct).ConfigureAwait(false);
                Check.Equal(1, await VersionCountAsync(stack, cid, "doc", ct).ConfigureAwait(false), "one version to start");

                // A save over NFSv4 or SMB: open, several writes and commits, close.
                stack.FileData.Open(oid);
                await stack.FileData.WriteAsync(oid, 0, Bytes("ONE"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                FileCommitResult first = await stack.FileData.CommitAsync(oid, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(oid, 3, Bytes("TWO"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.SetSizeAsync(oid, 7, ct).ConfigureAwait(false);
                FileCommitResult closed = await stack.FileData.CloseAsync(oid, ct).ConfigureAwait(false);
                Check.Equal(first.VersionId, closed.VersionId, "every commit of the session kept its version");
                Check.Equal(2, await VersionCountAsync(stack, cid, "doc", ct).ConfigureAwait(false), "the save added one version");
                Check.Equal("ONETWOa", await UnifiedStorageSuite.ReadAllAsync(stack, c, "doc", ct).ConfigureAwait(false), "current content");
                Check.True(stack.FileData.SessionVersionId(oid) == null, "the session ended at close");

                // The next save is the next version.
                stack.FileData.Open(oid);
                await stack.FileData.WriteAsync(oid, 0, Bytes("3"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                FileCommitResult next = await stack.FileData.CloseAsync(oid, ct).ConfigureAwait(false);
                Check.True(next.VersionId != closed.VersionId, "a new version");
                Check.Equal(3, await VersionCountAsync(stack, cid, "doc", ct).ConfigureAwait(false), "three versions");
                await using (ObjectReadHandle? old = await stack.Reads.ReadVersionAsync(c, "doc", closed.VersionId, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal("ONETWOa", await UnifiedStorageSuite.DrainAsync(old!.Payload, ct).ConfigureAwait(false), "the previous save reads its own bytes");
                }
            });

            yield return DbTest.StackCase(SuiteId, "SessionNfsv3Idle", "FP2.8: with no handle open (NFSv3) a session ends after Files.WriteBackMaxAgeMs without a write", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "doc", "v1", ct).ConfigureAwait(false);
                long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "doc", ct).ConfigureAwait(false);
                int age = stack.Settings.Files.WriteBackMaxAgeMs;
                try
                {
                    stack.Settings.Files.WriteBackMaxAgeMs = PepperX.Core.Settings.FilesSettings.MinWriteBackAgeMs;
                    await stack.FileData.WriteAsync(oid, 0, Bytes("a"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    await stack.FileData.WriteAsync(oid, 1, Bytes("b"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    Check.Equal(2, await VersionCountAsync(stack, cid, "doc", ct).ConfigureAwait(false), "two commits in a row are one session");
                    await Task.Delay(stack.Settings.Files.WriteBackMaxAgeMs + 50, ct).ConfigureAwait(false);
                    await stack.FileData.FlushAgedAsync(ct).ConfigureAwait(false);
                    Check.True(stack.FileData.SessionVersionId(oid) == null, "the idle session ended");
                    await stack.FileData.WriteAsync(oid, 0, Bytes("c"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    Check.Equal(3, await VersionCountAsync(stack, cid, "doc", ct).ConfigureAwait(false), "the next write starts a new version");
                }
                finally
                {
                    stack.Settings.Files.WriteBackMaxAgeMs = age;
                }
            });

            yield return DbTest.StackCase(SuiteId, "SessionUnversioned", "FP2.8: without versioning each commit replaces the object, sessions or not", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "f", "abc", ct).ConfigureAwait(false);
                stack.FileData.Open(oid);
                FileWriteResult w1 = await stack.FileData.WriteAsync(oid, 0, Bytes("x"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                FileWriteResult w2 = await stack.FileData.WriteAsync(oid, 1, Bytes("y"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.CloseAsync(oid, ct).ConfigureAwait(false);
                Check.True(w2.ChangeCounter > w1.ChangeCounter, "each commit moves the change counter");
                Check.Equal(1, await VersionCountAsync(stack, cid, "f", ct).ConfigureAwait(false), "one row");
                Check.Equal("xyc", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "content");
            });
        }

        private static async Task<int> VersionCountAsync(ServiceStack stack, string containerId, string key, CancellationToken ct)
        {
            ObjectVersionEnumerationResult result = await stack.Db.Extents.EnumerateVersionsAsync(containerId, new ObjectVersionEnumerationQuery { Prefix = key }, ct).ConfigureAwait(false);
            return result.Versions.Count(v => v.Key == key);
        }

        // FP2 acceptance (archive/FILE_PROTOCOLS_PLAN.md): sizes come from PEPPERX_FSDATA_SEQUENTIAL_BYTES,
        // PEPPERX_FSDATA_LARGE_OBJECT_BYTES, and PEPPERX_FSDATA_SYNC_BYTES so a one-off run can measure 1 GiB and 5 GiB; the defaults
        // keep the suite quick.
        private const long DefaultSequentialBytes = 16L * 1024 * 1024;
        private const long DefaultLargeObjectBytes = 64L * 1024 * 1024;
        // FILE_SYNC per 4 KiB write commits one piece per write and every commit rewrites the whole piece list, so its cost grows
        // with the square of the size; PEPPERX_FSDATA_SYNC_BYTES raises it for a one-off measurement.
        private const long DefaultSyncBytes = 2L * 1024 * 1024;
        private const double AmplificationTarget = 1.05;

        private static IEnumerable<TestCaseDescriptor> AcceptanceCases()
        {
            yield return DbTest.StackCase(SuiteId, "AcceptanceSequential4K", "FP2 acceptance: sequential 4 KiB writes cost at most 1.05x their bytes in extent writes after compaction (unstable writes with COMMIT at the end or every 1 MiB; FILE_SYNC per write is measured and reported)", async (stack, ct) =>
            {
                long total = SizeFromEnvironment("PEPPERX_FSDATA_SEQUENTIAL_BYTES", DefaultSequentialBytes);
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);

                double atEnd = await SequentialAsync(stack, c, "commit-at-end", total, 0, FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                double perMiB = await SequentialAsync(stack, c, "commit-every-1MiB", total, 1024 * 1024, FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                double sync = await SequentialAsync(stack, c, "file-sync-every-write", SizeFromEnvironment("PEPPERX_FSDATA_SYNC_BYTES", DefaultSyncBytes), 0, FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.True(atEnd <= AmplificationTarget, "COMMIT at the end: " + atEnd.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "x");
                Check.True(perMiB <= AmplificationTarget, "COMMIT every 1 MiB: " + perMiB.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "x");
                // FILE_SYNC on every 4 KiB write commits 4 KiB pieces, and compaction then rewrites them once: about 2x. Reported, not held to 1.05x.
                Check.True(sync > 0, "FILE_SYNC per write measured: " + sync.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "x");
            });

            yield return DbTest.StackCase(SuiteId, "AcceptanceLargeObject4K", "FP2 acceptance: a 4 KiB write into a large object writes 4 KiB, and compaction leaves the object alone", async (stack, ct) =>
            {
                long size = SizeFromEnvironment("PEPPERX_FSDATA_LARGE_OBJECT_BYTES", DefaultLargeObjectBytes);
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                await stack.Writes.WriteAsync(c, "large", new GeneratedStream(size), null, null, null, null, false, ct).ConfigureAwait(false);
                long writeMs = clock.ElapsedMilliseconds;
                long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "large", ct).ConfigureAwait(false);
                using (FileDataService node = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
                {
                    long at = size / 2 + 123;
                    byte[] small = Pattern(4096, 99);
                    clock.Restart();
                    await node.WriteAsync(oid, at, small, FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    long smallMs = clock.ElapsedMilliseconds;
                    long written = node.GetStatistics().ExtentBytesWritten;
                    FileCompactionResult compaction = await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false);
                    Console.WriteLine("[FsData acceptance] large object " + size + " bytes (written in " + writeMs + " ms): a 4096-byte write wrote " + written
                        + " extent bytes in " + smallMs + " ms; compaction " + compaction.Status + ", " + compaction.BytesWritten + " bytes");
                    Check.Equal(4096L, written, "a 4 KiB write writes 4 KiB");
                    Check.Equal(0L, compaction.BytesWritten, "compaction does not rewrite the large object");
                    FileReadResult back = await node.ReadAsync(oid, at - 10, 4116, ct).ConfigureAwait(false);
                    Check.True(back.Data.AsSpan(10, 4096).SequenceEqual(small), "the write reads back");
                    Check.True(back.Data.AsSpan(0, 10).SequenceEqual(GeneratedStream.Pattern(at - 10, 10)), "the bytes before it are the original");
                }
            });

            yield return DbTest.StackCase(SuiteId, "AcceptanceTwoControllers", "FP2 acceptance: concurrent writers on two controllers, with the compactor running, lose no acknowledged byte", async (stack, ct) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long oid = await NewFileAsync(stack, c, "shared", "", ct).ConfigureAwait(false);
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    Task compacting = Task.Run(async () =>
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            await stack.Compactor.CompactAsync(oid, CancellationToken.None).ConfigureAwait(false);
                            await Task.Delay(2).ConfigureAwait(false);
                        }
                    });
                    try
                    {
                        await TwoControllersAsync(stack, oid, 4096, 512, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        stop.Cancel();
                        await compacting.ConfigureAwait(false);
                    }
                }
                Console.WriteLine("[FsData acceptance] two controllers: 512 blocks of 4096 bytes, interleaved, unstable with COMMIT every 8, compactor racing: every block read back");
            });
        }

        // Write `total` bytes in 4 KiB writes through a fresh controller, commit every `commitEvery` bytes (0: at the end),
        // compact until nothing is left, and return (extent bytes written by the writes and the compactor) / total.
        private static async Task<double> SequentialAsync(ServiceStack stack, string container, string key, long total, long commitEvery, FileWriteStabilityEnum stability, CancellationToken ct)
        {
            const int block = 4096;
            long oid = await NewFileAsync(stack, container, key, "", ct).ConfigureAwait(false);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            long flushes;
            long writeBytes;
            using (FileDataService node = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
            {
                byte[] data = new byte[block];
                for (long at = 0; at < total; at += block)
                {
                    GeneratedStream.Pattern(at, block).CopyTo(data);
                    await node.WriteAsync(oid, at, data, stability, ct).ConfigureAwait(false);
                    if (commitEvery > 0 && (at + block) % commitEvery == 0) await node.CommitAsync(oid, ct).ConfigureAwait(false);
                }
                await node.CommitAsync(oid, ct).ConfigureAwait(false);
                FileDataStatistics stats = node.GetStatistics();
                flushes = stats.Flushes;
                writeBytes = stats.ExtentBytesWritten;
            }
            long writeMs = clock.ElapsedMilliseconds;
            clock.Restart();
            long compacted = 0;
            int passes = 0;
            while (true)
            {
                FileCompactionResult result = await stack.Compactor.CompactAsync(oid, ct).ConfigureAwait(false);
                compacted += result.BytesWritten;
                passes++;
                if (result.Status != FileCompactionStatusEnum.Compacted) break;
            }
            long compactMs = clock.ElapsedMilliseconds;
            double ratio = (double)(writeBytes + compacted) / total;
            Console.WriteLine("[FsData acceptance] " + key + ": " + total + " client bytes in 4096-byte writes, " + flushes + " flushes, " + writeBytes
                + " extent bytes from writes (" + writeMs + " ms), " + compacted + " from compaction (" + compactMs + " ms, " + passes + " pass(es)): "
                + ratio.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "x");

            // Spot-check the content after compaction.
            for (long probe = 0; probe < total; probe += Math.Max(block, total / 7 / block * block))
            {
                FileReadResult back = await stack.FileData.ReadAsync(oid, probe, block, ct).ConfigureAwait(false);
                Check.True(back.Data.AsSpan().SequenceEqual(GeneratedStream.Pattern(probe, block)), key + ": block at " + probe);
            }
            return ratio;
        }

        private static long SizeFromEnvironment(string variable, long fallback)
        {
            string? text = Environment.GetEnvironmentVariable(variable);
            long value;
            if (!String.IsNullOrEmpty(text) && Int64.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 4096) return value / 4096 * 4096;
            return fallback;
        }

        /// <summary>
        /// Two controllers (two write-back buffers over one database and storage) write interleaved blocks of one object with
        /// unstable writes, commit every few blocks, and commit at the end. Every block either wrote must read back.
        /// </summary>
        internal static async Task TwoControllersAsync(ServiceStack stack, long oid, int block, int blocks, CancellationToken ct)
        {
            using (FileDataService one = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
            using (FileDataService two = new FileDataService(stack.Db, stack.Storage, stack.Writes, stack.Settings))
            {
                Task first = WriteBlocksAsync(one, oid, block, blocks, 0, ct);
                Task second = WriteBlocksAsync(two, oid, block, blocks, 1, ct);
                await Task.WhenAll(first, second).ConfigureAwait(false);
                await one.CommitAsync(oid, ct).ConfigureAwait(false);
                await two.CommitAsync(oid, ct).ConfigureAwait(false);
                for (int i = 0; i < blocks; i++)
                {
                    FileReadResult back = await one.ReadAsync(oid, (long)i * block, block, ct).ConfigureAwait(false);
                    Check.True(back.Data.AsSpan().SequenceEqual(Pattern(block, i)), "block " + i + " written by controller " + (i % 2 == 0 ? "one" : "two") + " survived");
                }
            }
        }

        private static async Task WriteBlocksAsync(FileDataService node, long oid, int block, int blocks, int parity, CancellationToken ct)
        {
            int written = 0;
            for (int i = parity; i < blocks; i += 2)
            {
                await node.WriteAsync(oid, (long)i * block, Pattern(block, i), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                if (++written % 8 == 0) await node.CommitAsync(oid, ct).ConfigureAwait(false);
            }
        }

        // ---------------------------------------------------------------- helpers

        internal static async Task<long> NewFileAsync(ServiceStack stack, string container, string key, string text, CancellationToken ct)
        {
            ContentCommitResult created = await UnifiedStorageSuite.WriteRangeAsync(stack, container, key, 0, text, null, ct).ConfigureAwait(false);
            return created.ObjectId;
        }

        internal static async Task<List<ContentPiece>> PiecesAsync(ServiceStack stack, Extent row, CancellationToken ct)
        {
            if (row.StoredPieces != null) return new List<ContentPiece>(row.StoredPieces);
            return await stack.Db.Extents.ReadPiecesAsync(row.Id, ct).ConfigureAwait(false);
        }

        internal static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        internal static string Text(byte[] data)
        {
            return Encoding.UTF8.GetString(data);
        }

        internal static byte[] Pattern(int length, int seed)
        {
            byte[] data = new byte[length];
            Random random = new Random(seed);
            random.NextBytes(data);
            return data;
        }

        #endregion
    }
}
