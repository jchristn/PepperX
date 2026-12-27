namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The standard tree a file client writes for the object-view checks (archive/FILE_PROTOCOLS_PLAN.md FP4.8): nested folders, names
    /// that sort around <c>/</c> (<c>a-b</c> before <c>a/c</c>), a space and non-ASCII letters, an empty folder and an empty
    /// file, a small file stored inline, a large file built by several partial writes over piece boundaries, a sparse file, files
    /// cut by truncation (one back to inline), a mode change, a symbolic link, and (where kept) a hard link. Each step is applied
    /// to an in-memory copy too, which becomes the <see cref="FileTreeExpectation"/>. Thread safe (stateless).
    /// </summary>
    public static class FileTree
    {
        #region Public-Members

        /// <summary>
        /// The piece size the tree assumes for its container (the smallest allowed, 1 MiB), so a few MiB cross several pieces.
        /// </summary>
        public const int PieceBytes = 1048576;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write the tree into a container (created with <see cref="PieceBytes"/>) and return what it must look like.
        /// </summary>
        /// <param name="writer">Writer.</param>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The expectation.</returns>
        public static async Task<FileTreeExpectation> SeedAsync(IFileTreeWriter writer, string container, CancellationToken token)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (String.IsNullOrEmpty(container)) throw new ArgumentNullException(nameof(container));
            FileTreeExpectation e = new FileTreeExpectation { PieceBytes = PieceBytes };

            foreach (string folder in new string[] { "a", "a/d", "a b", "docs", "emptydir", "mode", "unicode" })
            {
                await writer.MakeDirectoryAsync(container, folder, token).ConfigureAwait(false);
                e.Objects[folder + "/"] = Array.Empty<byte>();
            }

            await WriteWholeAsync(writer, e, container, "a-b", Text("sorts before the folder a"), token).ConfigureAwait(false);
            await WriteWholeAsync(writer, e, container, "a/c", Text("inside a"), token).ConfigureAwait(false);
            await WriteWholeAsync(writer, e, container, "a/d/e.txt", Text("two folders down"), token).ConfigureAwait(false);
            await WriteWholeAsync(writer, e, container, "a b/space.txt", Text("a space in the folder name"), token).ConfigureAwait(false);
            await WriteWholeAsync(writer, e, container, "unicode/\u00e9t\u00e9 \u65e5\u672c.txt", Text("non-ASCII names"), token).ConfigureAwait(false);
            await WriteWholeAsync(writer, e, container, "zero", Array.Empty<byte>(), token).ConfigureAwait(false);

            // Inline: well under Files.InlineMaxBytes (4 KiB).
            e.InlineKey = "docs/readme.txt";
            await WriteWholeAsync(writer, e, container, e.InlineKey, Pattern(600, 1), token).ConfigureAwait(false);

            // A piece list over several extents: a whole write, a small write across the first piece boundary, and an append.
            e.FragmentedKey = "docs/big.bin";
            await WriteWholeAsync(writer, e, container, e.FragmentedKey, Pattern(PieceBytes * 2 + PieceBytes / 2, 2), token).ConfigureAwait(false);
            await WriteAtAsync(writer, e, container, e.FragmentedKey, PieceBytes - 100, Pattern(4096, 3), token).ConfigureAwait(false);
            await WriteAtAsync(writer, e, container, e.FragmentedKey, e.Objects[e.FragmentedKey].LongLength, Pattern(1000, 4), token).ConfigureAwait(false);

            // A hole before the only bytes.
            e.SparseKey = "docs/sparse.bin";
            await WriteAtAsync(writer, e, container, e.SparseKey, 1500000, Text("after the hole"), token).ConfigureAwait(false);

            // Truncation: still a piece list, and back to inline.
            await WriteWholeAsync(writer, e, container, "docs/trunc.txt", Pattern(10000, 5), token).ConfigureAwait(false);
            await TruncateAsync(writer, e, container, "docs/trunc.txt", 6000, token).ConfigureAwait(false);
            await WriteWholeAsync(writer, e, container, "docs/short.txt", Pattern(9000, 6), token).ConfigureAwait(false);
            await TruncateAsync(writer, e, container, "docs/short.txt", 100, token).ConfigureAwait(false);

            await WriteWholeAsync(writer, e, container, "mode/run.sh", Text("#!/bin/sh\necho hi\n"), token).ConfigureAwait(false);
            await writer.SetModeAsync(container, "mode/run.sh", "0755", token).ConfigureAwait(false);
            e.Modes["mode/run.sh"] = "0755";

            await writer.SymlinkAsync(container, "docs/latest", "readme.txt", token).ConfigureAwait(false);
            e.Symlinks["docs/latest"] = "readme.txt";
            e.Objects["docs/latest"] = Text("readme.txt");

            if (writer.SupportsHardLinks)
            {
                await writer.LinkAsync(container, e.InlineKey, "docs/readme-link.txt", token).ConfigureAwait(false);
                e.HardLinks["docs/readme-link.txt"] = e.InlineKey;
                e.Objects["docs/readme-link.txt"] = e.Objects[e.InlineKey];
            }
            return e;
        }

        /// <summary>
        /// Deterministic pseudo-random bytes.
        /// </summary>
        /// <param name="length">Length.</param>
        /// <param name="seed">Seed.</param>
        /// <returns>Bytes.</returns>
        public static byte[] Pattern(int length, int seed)
        {
            byte[] data = new byte[length];
            new Random(seed).NextBytes(data);
            return data;
        }

        #endregion

        #region Private-Methods

        private static byte[] Text(string value)
        {
            return Encoding.UTF8.GetBytes(value);
        }

        private static async Task WriteWholeAsync(IFileTreeWriter writer, FileTreeExpectation e, string container, string path, byte[] data, CancellationToken token)
        {
            await writer.WriteAsync(container, path, 0, data, token).ConfigureAwait(false);
            e.Objects[path] = (byte[])data.Clone();
        }

        private static async Task WriteAtAsync(IFileTreeWriter writer, FileTreeExpectation e, string container, string path, long offset, byte[] data, CancellationToken token)
        {
            await writer.WriteAsync(container, path, offset, data, token).ConfigureAwait(false);
            byte[] current = e.Objects.TryGetValue(path, out byte[]? existing) ? existing : Array.Empty<byte>();
            long end = Math.Max(current.LongLength, offset + data.LongLength);
            byte[] next = new byte[end];
            Buffer.BlockCopy(current, 0, next, 0, current.Length);
            Buffer.BlockCopy(data, 0, next, (int)offset, data.Length);
            e.Objects[path] = next;
        }

        private static async Task TruncateAsync(IFileTreeWriter writer, FileTreeExpectation e, string container, string path, long size, CancellationToken token)
        {
            await writer.TruncateAsync(container, path, size, token).ConfigureAwait(false);
            byte[] current = e.Objects[path];
            byte[] next = new byte[size];
            Buffer.BlockCopy(current, 0, next, 0, (int)Math.Min(size, current.LongLength));
            e.Objects[path] = next;
        }

        #endregion
    }
}
