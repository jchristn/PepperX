namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using PepperX.Core.Models;

    /// <summary>
    /// The exports a controller serves at one moment, indexed for the NFS frontend: by ID, by filehandle key, by name, and
    /// as the NFSv4 pseudo-root that joins export names (an export <c>team/shop</c> is reached through pseudo folder
    /// <c>team</c>).
    /// </summary>
    internal sealed class NfsExportSnapshot
    {
        #region Internal-Members

        /// <summary>
        /// The export list this snapshot was built from.
        /// </summary>
        internal IReadOnlyList<NfsExport> Source { get; }

        /// <summary>
        /// Served exports, ordered by name.
        /// </summary>
        internal IReadOnlyList<NfsServedExport> Exports { get; }

        #endregion

        #region Private-Members

        private readonly Dictionary<string, NfsServedExport> _ById = new Dictionary<string, NfsServedExport>(StringComparer.Ordinal);
        private readonly Dictionary<ulong, NfsServedExport> _ByKey = new Dictionary<ulong, NfsServedExport>();
        private readonly Dictionary<string, NfsServedExport> _ByName = new Dictionary<string, NfsServedExport>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SortedSet<string>> _PseudoChildren = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, string> _PseudoByKey = new Dictionary<ulong, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Build a snapshot.
        /// </summary>
        /// <param name="source">The export list.</param>
        /// <param name="exports">Served exports (those whose container exists).</param>
        internal NfsExportSnapshot(IReadOnlyList<NfsExport> source, List<NfsServedExport> exports)
        {
            Source = source;
            Exports = exports.OrderBy(e => e.Export.Name, StringComparer.OrdinalIgnoreCase).ToList();
            AddPseudo(String.Empty);
            foreach (NfsServedExport served in Exports)
            {
                _ById[served.Export.Id] = served;
                _ByKey[served.HandleKey] = served;
                _ByName[served.Export.Name] = served;
                string[] parts = served.Export.Name.Split('/');
                string path = String.Empty;
                for (int i = 0; i < parts.Length; i++)
                {
                    _PseudoChildren[path].Add(parts[i]);
                    if (i == parts.Length - 1) break;
                    path = path.Length == 0 ? parts[i] : path + "/" + parts[i];
                    AddPseudo(path);
                }
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The name of a container an export serves.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <returns>Name, or null when no export serves it.</returns>
        internal string? ContainerNameOf(string containerId)
        {
            foreach (NfsServedExport served in Exports)
                if (String.Equals(served.Container.Id, containerId, StringComparison.Ordinal)) return served.Container.Name;
            return null;
        }

        /// <summary>
        /// An export by ID, or null.
        /// </summary>
        /// <param name="id">Export ID.</param>
        /// <returns>The export, or null.</returns>
        internal NfsServedExport? ById(string id)
        {
            return _ById.TryGetValue(id, out NfsServedExport? served) ? served : null;
        }

        /// <summary>
        /// An export by filehandle key, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>The export, or null.</returns>
        internal NfsServedExport? ByKey(ulong key)
        {
            return _ByKey.TryGetValue(key, out NfsServedExport? served) ? served : null;
        }

        /// <summary>
        /// An export by its full name, or null.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The export, or null.</returns>
        internal NfsServedExport? ByName(string name)
        {
            return _ByName.TryGetValue(name, out NfsServedExport? served) ? served : null;
        }

        /// <summary>
        /// Whether a pseudo folder exists.
        /// </summary>
        /// <param name="path">Path, empty for the root.</param>
        /// <returns>True when it exists.</returns>
        internal bool IsPseudo(string path)
        {
            return _PseudoChildren.ContainsKey(path);
        }

        /// <summary>
        /// The pseudo folder a filehandle key names, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Path, or null.</returns>
        internal string? PseudoByKey(ulong key)
        {
            return _PseudoByKey.TryGetValue(key, out string? path) ? path : null;
        }

        /// <summary>
        /// The names in a pseudo folder: export names and pseudo folders, sorted.
        /// </summary>
        /// <param name="path">Path, empty for the root.</param>
        /// <returns>Names.</returns>
        internal IReadOnlyCollection<string> ChildrenOf(string path)
        {
            return _PseudoChildren.TryGetValue(path, out SortedSet<string>? names) ? names : (IReadOnlyCollection<string>)Array.Empty<string>();
        }

        /// <summary>
        /// The exports at or below a pseudo path.
        /// </summary>
        /// <param name="path">Path, empty for the root.</param>
        /// <returns>Exports.</returns>
        internal IEnumerable<NfsServedExport> Below(string path)
        {
            if (path.Length == 0) return Exports;
            return Exports.Where(e => e.Export.Name.Equals(path, StringComparison.OrdinalIgnoreCase) || e.Export.Name.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
        }

        #endregion

        #region Private-Methods

        private void AddPseudo(string path)
        {
            if (_PseudoChildren.ContainsKey(path)) return;
            _PseudoChildren[path] = new SortedSet<string>(StringComparer.Ordinal);
            _PseudoByKey[NfsFileHandleCodec.KeyOf(NfsSourceId.PseudoPrefix + path)] = path;
        }

        #endregion
    }
}
