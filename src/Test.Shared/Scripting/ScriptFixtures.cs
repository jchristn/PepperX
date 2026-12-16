namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;

    /// <summary>
    /// Reads the files under <c>Fixtures/scripting</c>.
    /// </summary>
    internal static class ScriptFixtures
    {
        #region Internal-Methods

        /// <summary>
        /// Read one file.
        /// </summary>
        /// <param name="name">Name below <c>Fixtures/scripting/</c>.</param>
        /// <returns>The file's bytes.</returns>
        internal static byte[] Read(string name)
        {
            using Stream stream = typeof(ScriptFixtures).Assembly.GetManifestResourceStream("Fixtures/scripting/" + name)
                ?? throw new FileNotFoundException("no fixture " + name);
            using MemoryStream copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        /// <summary>
        /// Names of the scripts taken from client libraries.
        /// </summary>
        /// <returns>Names for <see cref="Read"/>.</returns>
        internal static List<string> CorpusNames()
        {
            const string prefix = "Fixtures/scripting/";
            return typeof(ScriptFixtures).Assembly.GetManifestResourceNames()
                .Where(n => n.StartsWith(prefix + "corpus/", StringComparison.Ordinal) && n.EndsWith(".lua", StringComparison.Ordinal))
                .Select(n => n.Substring(prefix.Length))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
        }

        #endregion
    }
}
