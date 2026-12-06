namespace Test.Shared.ExternalClients
{
    using System;
    using System.Collections.Generic;
    using System.IO;

    /// <summary>
    /// The pinned images and library versions of <c>tests/clients.env</c> (D42), and the repository paths the
    /// real-client tests read (the interop scripts and the Postman collection). The file is found by walking up
    /// from the test binaries.
    /// </summary>
    public static class ClientPins
    {
        #region Public-Members

        /// <summary>
        /// The repository root (the directory holding <c>tests/clients.env</c>), or null when it is not found.
        /// </summary>
        public static string? RepositoryRoot
        {
            get
            {
                return _Root.Value;
            }
        }

        #endregion

        #region Private-Members

        private static readonly Lazy<string?> _Root = new Lazy<string?>(FindRoot);
        private static readonly Lazy<IReadOnlyDictionary<string, string>> _Values = new Lazy<IReadOnlyDictionary<string, string>>(Load);

        #endregion

        #region Public-Methods

        /// <summary>
        /// A value from <c>tests/clients.env</c>, or null when the file or the key is missing.
        /// </summary>
        /// <param name="key">Key, for example <c>REDIS_IMAGE</c>.</param>
        /// <returns>Value or null.</returns>
        public static string? Get(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            string? value;
            return _Values.Value.TryGetValue(key, out value) ? value : null;
        }

        /// <summary>
        /// A path under the repository root, or null when the root is not found.
        /// </summary>
        /// <param name="parts">Path segments below the root.</param>
        /// <returns>Absolute path or null.</returns>
        public static string? RepositoryPath(params string[] parts)
        {
            string? root = RepositoryRoot;
            if (root == null) return null;
            List<string> all = new List<string> { root };
            all.AddRange(parts);
            return Path.Combine(all.ToArray());
        }

        #endregion

        #region Private-Methods

        private static string? FindRoot()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "tests", "clients.env"))) return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }

        private static IReadOnlyDictionary<string, string> Load()
        {
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            string? path = RepositoryPath("tests", "clients.env");
            if (path == null || !File.Exists(path)) return values;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return values;
        }

        #endregion
    }
}
