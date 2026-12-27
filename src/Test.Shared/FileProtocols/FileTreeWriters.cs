namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The writers the file-written object view is checked with (archive/FILE_PROTOCOLS_PLAN.md FP4.8). The services writer is always
    /// there; FP7 adds an NFS writer and FP8 an SMB writer with <see cref="Register"/>, and every case that seeds a container
    /// through <see cref="All"/> then runs once per writer, the S3 client matrix included. Thread safe.
    /// </summary>
    public static class FileTreeWriters
    {
        #region Private-Members

        private static readonly object _Lock = new object();
        private static readonly List<KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>>> _Factories = new List<KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>>>
        {
            new KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>>("services", server => new ServiceFileTreeWriter(server)),
            // FP8.5: a real SMB client through the controller's SMB listener (or one the writer starts).
            new KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>>("smb", SmbFileTreeWriter.Create)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a writer. The factory returns null when the writer cannot run against a server (a listener not enabled, a
        /// client not installed); cases then skip it.
        /// </summary>
        /// <param name="name">Writer name, unique.</param>
        /// <param name="factory">Factory.</param>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="ArgumentException">A writer of that name exists.</exception>
        public static void Register(string name, Func<RestTestServer, IFileTreeWriter?> factory)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            lock (_Lock)
            {
                foreach (KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>> existing in _Factories)
                {
                    if (String.Equals(existing.Key, name, StringComparison.Ordinal)) throw new ArgumentException("A file tree writer named " + name + " is registered already.", nameof(name));
                }
                _Factories.Add(new KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>>(name, factory));
            }
        }

        /// <summary>
        /// The writers that can run against a server, in registration order.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <returns>Writers; dispose each.</returns>
        public static List<IFileTreeWriter> All(RestTestServer server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));
            List<Func<RestTestServer, IFileTreeWriter?>> factories = new List<Func<RestTestServer, IFileTreeWriter?>>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, Func<RestTestServer, IFileTreeWriter?>> f in _Factories) factories.Add(f.Value);
            }
            List<IFileTreeWriter> writers = new List<IFileTreeWriter>();
            foreach (Func<RestTestServer, IFileTreeWriter?> factory in factories)
            {
                IFileTreeWriter? writer = factory(server);
                if (writer != null) writers.Add(writer);
            }
            return writers;
        }

        #endregion
    }
}
