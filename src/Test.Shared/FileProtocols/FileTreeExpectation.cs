namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;

    /// <summary>
    /// What a container seeded by <see cref="FileTree.SeedAsync"/> must look like over the object protocols: every key with its
    /// bytes (folders as zero-byte keys ending in <c>/</c>), the modes set, the symbolic links, and which files were written in
    /// pieces. Not thread safe.
    /// </summary>
    public sealed class FileTreeExpectation
    {
        #region Public-Members

        /// <summary>
        /// Every key and its content, folders included.
        /// </summary>
        public Dictionary<string, byte[]> Objects { get; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        /// <summary>
        /// Keys whose mode was set, with the octal mode.
        /// </summary>
        public Dictionary<string, string> Modes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Symbolic links and their targets.
        /// </summary>
        public Dictionary<string, string> Symlinks { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Second names of files (hard links), new name to existing name.
        /// </summary>
        public Dictionary<string, string> HardLinks { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// The large file written by several partial writes, so it is a piece list over several extents.
        /// </summary>
        public string FragmentedKey { get; set; } = String.Empty;

        /// <summary>
        /// A small file stored inline.
        /// </summary>
        public string InlineKey { get; set; } = String.Empty;

        /// <summary>
        /// A file with a hole.
        /// </summary>
        public string SparseKey { get; set; } = String.Empty;

        /// <summary>
        /// The piece size of the container the tree was written into.
        /// </summary>
        public int PieceBytes { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Every key in S3 listing order (byte order of the UTF-8 keys).
        /// </summary>
        /// <returns>Keys.</returns>
        public List<string> SortedKeys()
        {
            return Sorted(Objects.Keys);
        }

        /// <summary>
        /// The keys under a prefix in S3 listing order.
        /// </summary>
        /// <param name="prefix">Prefix.</param>
        /// <returns>Keys.</returns>
        public List<string> SortedKeys(string prefix)
        {
            return Sorted(Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)));
        }

        /// <summary>
        /// What a delimiter listing under a prefix returns: the keys directly under it and the common prefixes, each in S3
        /// order.
        /// </summary>
        /// <param name="prefix">Prefix (empty or ending in the delimiter).</param>
        /// <param name="delimiter">Delimiter.</param>
        /// <param name="commonPrefixes">The common prefixes.</param>
        /// <returns>The keys.</returns>
        public List<string> DelimitedKeys(string prefix, string delimiter, out List<string> commonPrefixes)
        {
            List<string> keys = new List<string>();
            HashSet<string> prefixes = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in Objects.Keys)
            {
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                int at = key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                if (at < 0) keys.Add(key);
                else prefixes.Add(key.Substring(0, at + delimiter.Length));
            }
            commonPrefixes = Sorted(prefixes);
            return Sorted(keys);
        }

        /// <summary>
        /// Order keys as S3 does: by the bytes of their UTF-8 form.
        /// </summary>
        /// <param name="keys">Keys.</param>
        /// <returns>Sorted copy.</returns>
        public static List<string> Sorted(IEnumerable<string> keys)
        {
            List<string> list = keys.ToList();
            list.Sort((a, b) => CompareBytes(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b)));
            return list;
        }

        #endregion

        #region Private-Methods

        private static int CompareBytes(byte[] a, byte[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            }
            return a.Length.CompareTo(b.Length);
        }

        #endregion
    }
}
