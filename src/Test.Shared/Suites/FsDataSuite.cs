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
    /// FILE_PROTOCOLS_PLAN.md FP2.9: the file data path. Range reads over pieces and holes, range writes as one new extent and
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
                FileWriteResult w = await stack.FileData.WriteAsync(oid, 10, Bytes("world"), ct).ConfigureAwait(false);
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
                await stack.FileData.WriteAsync(oid, offset, data, ct).ConfigureAwait(false);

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
                FileWriteResult w = await stack.FileData.WriteAsync(oid, 1, Bytes("ZZZZ"), ct).ConfigureAwait(false);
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
