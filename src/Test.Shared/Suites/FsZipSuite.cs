namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Files and folders as one zip archive (archive/FILE_PROTOCOLS_PLAN.md FP28), in both modes. The route is in <see cref="FsApiSuite"/>.
    /// </summary>
    public static class FsZipSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsZip";

        #endregion

        #region Private-Members

        private const int _File = 0x81A4;
        private const long _FourGigabytes = 4L * 1024 * 1024 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(SuiteId, "Files and folders as one zip archive (FP28)", new List<TestCaseDescriptor>
            {
                DbTest.StackCase(SuiteId, "Contents", "Files, empty and nested folders, times, execute bits, and links are in the archive; a link that leaves it is listed instead", ContentsAsync),
                DbTest.StackCase(SuiteId, "Names", "Names that are not text, or not safe to unpack, are written so that they are, and no two are the same", NamesAsync),
                DbTest.StackCase(SuiteId, "ManyFiles", "A folder of several pages, with folders on both sides of a page's end", ManyFilesAsync),
                DbTest.StackCase(SuiteId, "WholeContainer", "The root folder is the whole container, and an empty one is an empty archive", WholeContainerAsync),
                DbTest.StackCase(SuiteId, "Refused", "An entry that is not there or is malformed is refused before anything is written", RefusedAsync),
                Case("Links", "Which links stay inside", _ => { Links(); return Task.CompletedTask; }),
                Case("LargeFile", "A file over 4 GB, and what follows it, can be read", LargeFileAsync),
                Case("ManyEntries", "An archive of more than 65,535 entries can be read", ManyEntriesAsync),
                Case("CutShort", "A file that ends early fails the archive, which then has no directory", CutShortAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, name, body);
        }

        private static async Task ContentsAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            foreach (string key in new string[] { "docs/readme.txt", "docs/a/b/deep.txt", "docs/run.sh", "other/readme.txt", "alone" })
                await UnifiedStorageSuite.WriteAsync(stack, c, key, "content of " + key, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(stack, c, "docs/zero", "", ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "docs/empty", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "docs/a/up", new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = "../readme.txt" }, ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "docs/out", new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = "../../etc/passwd" }, ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "docs/pipe", new FsCreateRequest { Kind = FsEntryKindEnum.Fifo }, ct).ConfigureAwait(false);
            DateTime at = new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc);
            await stack.Namespace.SetAttributesAsync(c, "docs/run.sh", new PepperX.Core.Models.FileAttributes { Mode = "0750", ModifiedUtc = at }, ct).ConfigureAwait(false);

            (string name, byte[] bytes) = await ZipAsync(stack, c, ct, "docs", "docs/a", "other/readme.txt", "alone").ConfigureAwait(false);
            Check.Equal(c + ".zip", name, "named after the container");
            using (ZipArchive zip = Open(bytes))
            {
                Check.Equal("alone|docs/|docs/a/|docs/a/b/|docs/a/b/deep.txt|docs/a/up|docs/empty/|docs/readme.txt|docs/run.sh|docs/zero|NOT INCLUDED.txt|readme.txt",
                    String.Join("|", zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)), "the entries");
                foreach (string key in new string[] { "docs/readme.txt", "docs/a/b/deep.txt", "docs/run.sh", "alone" }) Check.Equal("content of " + key, Text(zip, key), key);
                Check.Equal("content of other/readme.txt", Text(zip, "readme.txt"), "a file chosen by itself is at the top");
                Check.Equal("", Text(zip, "docs/zero"), "an empty file");
                Check.Equal("../readme.txt", Text(zip, "docs/a/up"), "a link holds its target");
                Check.Equal(0xA1FF, Mode(zip, "docs/a/up"), "and is a link");
                Check.Equal(0x41ED, Mode(zip, "docs/empty/"), "a folder");
                Check.Equal(0x81EC, Mode(zip, "docs/run.sh"), "an executable: 0644 with its own execute bits");
                Check.Equal(_File, Mode(zip, "docs/readme.txt"), "a file");
                Check.Equal(at, DateTime.SpecifyKind(zip.GetEntry("docs/run.sh")!.LastWriteTime.DateTime, DateTimeKind.Utc), "its time");
                string note = Text(zip, "NOT INCLUDED.txt");
                Check.True(note.Contains("docs/out: a link to '../../etc/passwd'", StringComparison.Ordinal) && note.Contains("docs/pipe: ", StringComparison.Ordinal), note);
            }
            Check.Equal("docs.zip", (await ZipAsync(stack, c, ct, "docs").ConfigureAwait(false)).Name, "one folder names the archive");
            Check.Equal("readme.txt.zip", (await ZipAsync(stack, c, ct, "other/readme.txt").ConfigureAwait(false)).Name, "and one file");
        }

        private static async Task NamesAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            string binary = RedisKeyCodec.Decode(new byte[] { (byte)'d', (byte)'/', 0xFF, (byte)'x' });
            string[] keys = new string[] { "d/a\\b", "d/a%5Cb", "d/line\nbreak", "d/C:", binary, "d/\u00e9\u4e2d\ud83d\ude00", "C:evil", "one/Same.txt", "two/same.TXT", "three/same.txt" };
            foreach (string key in keys) await UnifiedStorageSuite.WriteAsync(stack, c, key, "content of " + RedisKeyCodec.Display(key), ct).ConfigureAwait(false);
            byte[] bytes = (await ZipAsync(stack, c, ct, "d", "C:evil", "one/Same.txt", "two/same.TXT", "three/same.txt").ConfigureAwait(false)).Bytes;
            using (ZipArchive zip = Open(bytes))
            {
                List<string> names = zip.Entries.Select(e => e.FullName).ToList();
                Check.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "no two are the same: " + String.Join("|", names));
                foreach (string name in names) Check.False(name.StartsWith('/') || name.Contains('\\') || name.Split('/').Contains("..") || name.Any(Char.IsControl) || (name.Length > 1 && name[1] == ':'), "safe: " + name);
                Check.Equal("content of d/a%5Cb", Text(zip, "d/a%5Cb"), "the file that has the name keeps it");
                string moved = names.Single(n => n.StartsWith("d/a%5Cb~", StringComparison.Ordinal));
                Check.Equal("content of " + RedisKeyCodec.Display("d/a\\b"), Text(zip, moved), "and the other gets its object ID");
                Check.Equal("content of " + RedisKeyCodec.Display(binary), Text(zip, "d/%FFx"), "bytes that are not text");
                Check.True(names.Contains("d/line%0Abreak") && names.Contains("d/C:") && names.Contains("C%3Aevil"), String.Join("|", names));
                Check.True(names.Contains("d/\u00e9\u4e2d\ud83d\ude00"), "UTF-8 names stay");
                Check.True(names.Contains("Same.txt") && names.Contains("same (2).TXT") && names.Contains("same (3).txt"), "files of several folders with one name");
            }
        }

        private static async Task ManyFilesAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            // The names of a page of 1000 end at f0999.
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 2100; i++) keys.Add(i == 998 || i == 999 || i == 1000 || i == 2099 ? "m/f" + i.ToString("D4") + "/in" : "m/f" + i.ToString("D4"));
            await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (key, token) => await UnifiedStorageSuite.WriteAsync(stack, c, key, key, token).ConfigureAwait(false)).ConfigureAwait(false);
            using (ZipArchive zip = Open((await ZipAsync(stack, c, ct, "m").ConfigureAwait(false)).Bytes))
            {
                List<string> files = zip.Entries.Select(e => e.FullName).Where(n => !n.EndsWith('/')).ToList();
                Check.Equal(keys.Count, files.Count, "every file once");
                Check.True(keys.SetEquals(files), "the same files");
                Check.Equal(5, zip.Entries.Count - files.Count, "folders");
                foreach (string key in new string[] { "m/f0999/in", "m/f1001", "m/f2099/in" }) Check.Equal(key, Text(zip, key), "content");
            }
        }

        private static async Task WholeContainerAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            using (ZipArchive zip = Open((await ZipAsync(stack, c, ct, "").ConfigureAwait(false)).Bytes)) Check.Equal(0, zip.Entries.Count, "an empty archive");
            await UnifiedStorageSuite.WriteAsync(stack, c, "a", "1", ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(stack, c, "b/c", "2", ct).ConfigureAwait(false);
            (string name, byte[] bytes) = await ZipAsync(stack, c, ct, "/", "b").ConfigureAwait(false);
            Check.Equal(c + ".zip", name, "named after the container");
            using (ZipArchive zip = Open(bytes)) Check.Equal("a|b/|b/c", String.Join("|", zip.Entries.Select(e => e.FullName)), "everything, once");
        }

        private static async Task RefusedAsync(ServiceStack stack, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(stack, c, "a", "1", ct).ConfigureAwait(false);
            await Check.ThrowsAsync<FileSystemException>(() => stack.Files.PrepareZipAsync(c, Paths("a", "missing"), ct), "missing").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentException>(() => stack.Files.PrepareZipAsync(c, new FileZipRequest(), ct), "nothing").ConfigureAwait(false);
            await Check.ThrowsAsync<InvalidKeyException>(() => stack.Files.PrepareZipAsync(c, Paths("../a"), ct), "a path that leaves").ConfigureAwait(false);
            await Check.ThrowsAsync<ContainerNotFoundException>(() => stack.Files.PrepareZipAsync("no-such-container", Paths("a"), ct), "no container").ConfigureAwait(false);

            // Deleted after the archive was asked for: it is left out, and the rest is there.
            await UnifiedStorageSuite.WriteAsync(stack, c, "b", "2", ct).ConfigureAwait(false);
            FileZipArchive archive = await stack.Files.PrepareZipAsync(c, Paths("a", "b"), ct).ConfigureAwait(false);
            await stack.Namespace.RemoveAsync(c, "a", ct).ConfigureAwait(false);
            using (MemoryStream output = new MemoryStream())
            {
                await stack.Files.WriteZipAsync(archive, output, ct).ConfigureAwait(false);
                using (ZipArchive zip = Open(output.ToArray())) Check.Equal("b", String.Join("|", zip.Entries.Select(e => e.FullName)), "the rest");
            }
        }

        private static void Links()
        {
            foreach ((string Name, string Target, bool Inside) row in new (string, string, bool)[]
            {
                ("l", "x", true), ("l", "./a/b", true), ("l", "../x", false), ("a/l", "../x", true), ("a/l", "../../x", false), ("a/b/l", "../../x", true),
                ("l", "/etc/passwd", false), ("a/l", "b/../../x", false), ("a/l", "b/../x", false), ("l", "", false), ("l", "..", false), ("a/l", "..", true),
                ("l", "a\\..\\..\\x", false), ("l", "C:x", false), ("a/l", "../../../../x", false), ("l", ".//../x", false)
            })
                Check.Equal(row.Inside, FileSystemApiService.StaysInside(row.Name, row.Target), row.Name + " -> " + row.Target);
        }

        private static async Task LargeFileAsync(CancellationToken ct)
        {
            string path = Path.Combine(Path.GetTempPath(), "pepperx-zip-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await using (FileStream file = File.Create(path))
                {
                    ZipStreamWriter zip = new ZipStreamWriter(file);
                    await zip.WriteAsync("large", _File, DateTime.UtcNow, new ZeroStream(_FourGigabytes + 5), _FourGigabytes + 5, ct).ConfigureAwait(false);
                    await zip.WriteAsync("after", _File, DateTime.UtcNow, new MemoryStream(Encoding.UTF8.GetBytes("small")), 5, ct).ConfigureAwait(false);
                    await zip.FinishAsync(ct).ConfigureAwait(false);
                }
                using (ZipArchive zip = ZipFile.OpenRead(path))
                {
                    Check.Equal(_FourGigabytes + 5, zip.GetEntry("large")!.Length, "its size");
                    Check.Equal("small", Text(zip, "after"), "what follows it");
                    byte[] buffer = new byte[1024 * 1024];
                    long total = 0;
                    await using (Stream content = zip.GetEntry("large")!.Open())
                    {
                        int got;
                        while ((got = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) total += got;
                    }
                    Check.Equal(_FourGigabytes + 5, total, "its content");
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static async Task ManyEntriesAsync(CancellationToken ct)
        {
            using (MemoryStream output = new MemoryStream())
            {
                ZipStreamWriter zip = new ZipStreamWriter(output);
                for (int i = 0; i < 70000; i++) await zip.WriteAsync("f" + i, _File, DateTime.UtcNow, new byte[] { (byte)i }, ct).ConfigureAwait(false);
                await zip.FinishAsync(ct).ConfigureAwait(false);
                using (ZipArchive read = Open(output.ToArray()))
                {
                    Check.Equal(70000, read.Entries.Count, "entries");
                    Check.Equal("f69999", read.Entries[69999].FullName, "the last");
                }
            }
        }

        private static async Task CutShortAsync(CancellationToken ct)
        {
            using (MemoryStream output = new MemoryStream())
            {
                ZipStreamWriter zip = new ZipStreamWriter(output);
                await Check.ThrowsAsync<IOException>(() => zip.WriteAsync("f", _File, DateTime.UtcNow, new ZeroStream(10), 11, ct), "short").ConfigureAwait(false);
                byte[] written = output.ToArray();
                Check.Throws<InvalidDataException>(() => Open(written).Dispose(), "not an archive");
            }
        }

        private static FileZipRequest Paths(params string[] paths)
        {
            return new FileZipRequest { Entries = paths.Select(path => new FileEntryReference { Path = path }).ToList() };
        }

        private static async Task<(string Name, byte[] Bytes)> ZipAsync(ServiceStack stack, string container, CancellationToken ct, params string[] paths)
        {
            using (MemoryStream output = new MemoryStream())
            {
                FileZipArchive archive = await stack.Files.PrepareZipAsync(container, Paths(paths), ct).ConfigureAwait(false);
                await stack.Files.WriteZipAsync(archive, output, ct).ConfigureAwait(false);
                return (archive.FileName, output.ToArray());
            }
        }

        private static ZipArchive Open(byte[] bytes)
        {
            return new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        }

        private static int Mode(ZipArchive zip, string name)
        {
            return (int)((uint)zip.GetEntry(name)!.ExternalAttributes >> 16);
        }

        private static string Text(ZipArchive zip, string name)
        {
            ZipArchiveEntry entry = zip.GetEntry(name) ?? throw new InvalidOperationException("The archive has no '" + name + "'.");
            using (StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8)) return reader.ReadToEnd();
        }

        #endregion

        #region Private-Classes

        private sealed class ZeroStream : Stream
        {
            private long _Left;

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            internal ZeroStream(long length)
            {
                _Left = length;
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int got = (int)Math.Min(count, _Left);
                Array.Clear(buffer, offset, got);
                _Left -= got;
                return got;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }
        }

        #endregion
    }
}
