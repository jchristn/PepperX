namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;

    /// <summary>
    /// Server-side CPU and memory accounting from the servers' cgroup v2 files. The bench stack mounts the
    /// Docker host's <c>/sys/fs/cgroup</c> into the harness container read-only and passes each server's
    /// container id, so the harness can charge CPU time to each workload without touching the servers.
    /// </summary>
    public sealed class ServerResources
    {
        #region Private-Members

        private readonly Dictionary<string, string> _Directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Resolve the cgroup directory of each named container.
        /// </summary>
        /// <param name="root">The mounted cgroup root, such as <c>/host-cgroup</c>.</param>
        /// <param name="containers">Target name to container id (full or a unique prefix of at least 12 characters).</param>
        public ServerResources(string root, IDictionary<string, string> containers)
        {
            if (String.IsNullOrEmpty(root) || containers == null || containers.Count == 0) return;
            if (!Directory.Exists(root))
            {
                Console.WriteLine("  cgroup root " + root + " not found: server CPU and memory are not recorded");
                return;
            }

            List<string> candidates;
            try
            {
                candidates = Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine("  cgroup scan failed: " + ex.Message);
                return;
            }

            foreach (KeyValuePair<string, string> kv in containers)
            {
                string id = kv.Value.Trim();
                string? match = candidates.FirstOrDefault(d =>
                {
                    string name = Path.GetFileName(d);
                    return (name.StartsWith(id, StringComparison.Ordinal) || name.StartsWith("docker-" + id, StringComparison.Ordinal))
                        && File.Exists(Path.Combine(d, "cpu.stat"));
                });
                if (match == null) Console.WriteLine("  no cgroup found for " + kv.Key + " (" + id + "): its CPU is not recorded");
                else _Directories[kv.Key] = match;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True when the target's cgroup was found.
        /// </summary>
        /// <param name="target">Target name.</param>
        /// <returns>True when tracked.</returns>
        public bool Tracks(string target)
        {
            return _Directories.ContainsKey(target);
        }

        /// <summary>
        /// The target's cumulative CPU time in microseconds, or null.
        /// </summary>
        /// <param name="target">Target name.</param>
        /// <returns>Microseconds, or null.</returns>
        public long? CpuMicroseconds(string target)
        {
            if (!_Directories.TryGetValue(target, out string? dir)) return null;
            try
            {
                foreach (string line in File.ReadAllLines(Path.Combine(dir, "cpu.stat")))
                {
                    if (line.StartsWith("usage_usec ", StringComparison.Ordinal)
                        && Int64.TryParse(line.Substring(11), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return v;
                }
            }
            catch (IOException)
            {
            }
            return null;
        }

        /// <summary>
        /// The target's current memory charge (cgroup <c>memory.current</c>) in bytes, or null.
        /// </summary>
        /// <param name="target">Target name.</param>
        /// <returns>Bytes, or null.</returns>
        public long? MemoryBytes(string target)
        {
            if (!_Directories.TryGetValue(target, out string? dir)) return null;
            try
            {
                string text = File.ReadAllText(Path.Combine(dir, "memory.current")).Trim();
                if (Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return v;
            }
            catch (IOException)
            {
            }
            return null;
        }

        #endregion
    }
}
