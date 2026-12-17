namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The libraries of a script scope at one moment. Immutable: a change gives a new catalog.
    /// </summary>
    internal sealed class FunctionCatalog
    {
        #region Internal-Members

        /// <summary>A catalog without libraries, for a scope that never had one.</summary>
        internal static FunctionCatalog Empty { get; } = new FunctionCatalog(0, Array.Empty<FunctionLibrary>(), Array.Empty<FunctionLibrary>());

        /// <summary>Epoch of the scope. It grows with each change.</summary>
        internal long Epoch { get; }

        /// <summary>Libraries by name.</summary>
        internal IReadOnlyDictionary<string, FunctionLibrary> Libraries => _Libraries;

        /// <summary>How many functions there are.</summary>
        internal int FunctionCount => _Owners.Count;

        /// <summary>Memory of all libraries, see <see cref="FunctionLibrary.Size"/>.</summary>
        internal long Bytes { get; } = 0;

        #endregion

        #region Private-Members

        private readonly SortedDictionary<string, FunctionLibrary> _Libraries = new SortedDictionary<string, FunctionLibrary>(StringComparer.Ordinal);
        private readonly Dictionary<string, FunctionLibrary> _Owners = new Dictionary<string, FunctionLibrary>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="epoch">Epoch.</param>
        /// <param name="existing">Libraries that are there already. When two have the same function, the first one keeps it: what is
        /// stored must not make the other libraries unusable.</param>
        /// <param name="added">New libraries.</param>
        /// <exception cref="CommandException">A new library has the name or a function of another one.</exception>
        internal FunctionCatalog(long epoch, IEnumerable<FunctionLibrary> existing, IEnumerable<FunctionLibrary> added)
        {
            ArgumentNullException.ThrowIfNull(existing);
            ArgumentNullException.ThrowIfNull(added);
            Epoch = epoch;
            foreach (FunctionLibrary library in existing)
            {
                if (!_Libraries.TryAdd(library.Name, library)) continue;
                foreach (string function in library.FunctionNames) _Owners.TryAdd(function, library);
                Bytes += library.Size;
            }
            foreach (FunctionLibrary library in added)
            {
                if (!_Libraries.TryAdd(library.Name, library)) throw new CommandException("ERR Library " + library.Name + " already exists");
                foreach (string function in library.FunctionNames)
                {
                    if (!_Owners.TryAdd(function, library)) throw new CommandException("ERR Function " + function + " already exists");
                }
                Bytes += library.Size;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Find the library of a function.
        /// </summary>
        /// <param name="name">Function name in any letter case.</param>
        /// <returns>The library, or null.</returns>
        internal FunctionLibrary? Owner(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return _Owners.GetValueOrDefault(name);
        }

        /// <summary>
        /// Put the compiled form of a library in its place. That is no change, so the epoch stays.
        /// </summary>
        /// <param name="compiled">Compiled library.</param>
        /// <returns>New catalog.</returns>
        internal FunctionCatalog WithCompiled(FunctionLibrary compiled)
        {
            ArgumentNullException.ThrowIfNull(compiled);
            Dictionary<string, FunctionLibrary> all = new Dictionary<string, FunctionLibrary>(_Libraries, StringComparer.Ordinal);
            all[compiled.Name] = compiled;
            return new FunctionCatalog(Epoch, all.Values, Array.Empty<FunctionLibrary>());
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
            return new FunctionCatalog(Epoch + 1, kept.Values, added);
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
            return new FunctionCatalog(Epoch + 1, kept, Array.Empty<FunctionLibrary>());
        }

        /// <summary>
        /// Remove every library.
        /// </summary>
        /// <returns>New catalog with the next epoch.</returns>
        internal FunctionCatalog Cleared()
        {
            return new FunctionCatalog(Epoch + 1, Array.Empty<FunctionLibrary>(), Array.Empty<FunctionLibrary>());
        }

        #endregion
    }
}
