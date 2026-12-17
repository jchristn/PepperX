namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// The libraries of a script scope at one moment. Immutable: a change gives a new catalog.
    /// </summary>
    internal sealed class FunctionCatalog
    {
        #region Internal-Members

        /// <summary>A catalog without libraries, for a scope that never had one.</summary>
        internal static FunctionCatalog Empty { get; } = new FunctionCatalog(0, new List<FunctionLibrary>());

        /// <summary>Epoch of the scope. It grows with each change.</summary>
        internal long Epoch { get; }

        /// <summary>Libraries by name.</summary>
        internal IReadOnlyDictionary<string, FunctionLibrary> Libraries => _Libraries;

        /// <summary>How many functions there are.</summary>
        internal int FunctionCount => _Functions.Count;

        /// <summary>Source bytes of all libraries.</summary>
        internal long Bytes { get; } = 0;

        #endregion

        #region Private-Members

        private readonly SortedDictionary<string, FunctionLibrary> _Libraries = new SortedDictionary<string, FunctionLibrary>(StringComparer.Ordinal);
        private readonly Dictionary<string, ScriptDefinition> _Functions = new Dictionary<string, ScriptDefinition>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="epoch">Epoch.</param>
        /// <param name="libraries">Libraries.</param>
        /// <exception cref="CommandException">Two libraries have the same name or the same function.</exception>
        internal FunctionCatalog(long epoch, IEnumerable<FunctionLibrary> libraries)
        {
            ArgumentNullException.ThrowIfNull(libraries);
            Epoch = epoch;
            foreach (FunctionLibrary library in libraries)
            {
                if (!_Libraries.TryAdd(library.Name, library)) throw new CommandException("ERR Library " + library.Name + " already exists");
                foreach (KeyValuePair<string, ScriptDefinition> function in library.Functions)
                {
                    if (!_Functions.TryAdd(function.Key, function.Value)) throw new CommandException("ERR Function " + function.Key + " already exists");
                }
                Bytes += library.Source.Length + library.Code.Size;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Find a function.
        /// </summary>
        /// <param name="name">Name in any letter case.</param>
        /// <returns>The function, or null.</returns>
        internal ScriptDefinition? Find(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return _Functions.GetValueOrDefault(name);
        }

        /// <summary>
        /// Add libraries.
        /// </summary>
        /// <param name="added">Libraries.</param>
        /// <param name="replace">Whether they replace libraries of the same name.</param>
        /// <returns>New catalog with the next epoch.</returns>
        /// <exception cref="CommandException">A name is taken, with Redis's text.</exception>
        internal FunctionCatalog With(IReadOnlyList<FunctionLibrary> added, bool replace)
        {
            ArgumentNullException.ThrowIfNull(added);
            Dictionary<string, FunctionLibrary> kept = new Dictionary<string, FunctionLibrary>(_Libraries, StringComparer.Ordinal);
            if (replace)
            {
                foreach (FunctionLibrary library in added) kept.Remove(library.Name);
            }
            // The library that comes later gets the error, so the new ones come last.
            List<FunctionLibrary> all = new List<FunctionLibrary>(kept.Values);
            all.AddRange(added);
            return new FunctionCatalog(Epoch + 1, all);
        }

        /// <summary>
        /// Remove a library.
        /// </summary>
        /// <param name="name">Library name.</param>
        /// <returns>New catalog with the next epoch.</returns>
        /// <exception cref="CommandException">There is no such library.</exception>
        internal FunctionCatalog Without(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            if (!_Libraries.ContainsKey(name)) throw new CommandException("ERR Library not found");
            List<FunctionLibrary> kept = new List<FunctionLibrary>();
            foreach (FunctionLibrary library in _Libraries.Values)
            {
                if (!String.Equals(library.Name, name, StringComparison.Ordinal)) kept.Add(library);
            }
            return new FunctionCatalog(Epoch + 1, kept);
        }

        /// <summary>
        /// Remove every library.
        /// </summary>
        /// <returns>New catalog with the next epoch.</returns>
        internal FunctionCatalog Cleared()
        {
            return new FunctionCatalog(Epoch + 1, new List<FunctionLibrary>());
        }

        #endregion
    }
}
