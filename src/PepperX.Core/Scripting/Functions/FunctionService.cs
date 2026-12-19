namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;

    /// <summary>
    /// The function libraries of a node. With a shared store, every use first compares the epoch of its scope, so that a library
    /// is known on every node as soon as <c>FUNCTION LOAD</c> has answered. Thread-safe.
    /// </summary>
    internal sealed class FunctionService
    {
        #region Internal-Members

        /// <summary>Reply to a function name that is not known.</summary>
        internal const string NotFound = "ERR Function not found";

        #endregion

        #region Private-Members

        private const int _MaxAttempts = 20;
        private const int _CachedBytesFactor = 4;
        private static readonly TimeSpan _RestoreDuration = TimeSpan.FromSeconds(5);

        private readonly ScriptHost _Host;
        private readonly ScriptingSettings _Settings;
        private readonly IFunctionMethods? _Store;
        private readonly IExtentStorageDriver? _Storage;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, LinkedListNode<KeyValuePair<string, FunctionCatalog>>> _Catalogs = new Dictionary<string, LinkedListNode<KeyValuePair<string, FunctionCatalog>>>(StringComparer.Ordinal);
        private readonly LinkedList<KeyValuePair<string, FunctionCatalog>> _Recent = new LinkedList<KeyValuePair<string, FunctionCatalog>>();
        private readonly SemaphoreSlim[] _Changing = new SemaphoreSlim[16];
        private long _Bytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="host">Compiles libraries.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="store">Libraries of all nodes, or null when this process has the only copy.</param>
        /// <param name="storage">Extent storage, which gets a copy for metadata rebuilds, or null.</param>
        internal FunctionService(ScriptHost host, ScriptingSettings settings, IFunctionMethods? store, IExtentStorageDriver? storage = null)
        {
            _Host = host ?? throw new ArgumentNullException(nameof(host));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Store = store;
            _Storage = storage;
            for (int i = 0; i < _Changing.Length; i++) _Changing[i] = new SemaphoreSlim(1, 1);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The libraries of a scope as they are now. Those that this node has not used yet are not compiled, so that one that fails
        /// or takes long concerns only its own callers.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Catalog.</returns>
        internal async Task<FunctionCatalog> CurrentAsync(string scope, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(scope);
            FunctionCatalog known = Cached(scope);
            if (_Store == null) return known;
            if (await _Store.ReadEpochAsync(scope, token).ConfigureAwait(false) == known.Epoch) return known;

            FunctionLibraryManifest stored = await _Store.ReadAsync(scope, token).ConfigureAwait(false);
            List<FunctionLibrary> libraries = new List<FunctionLibrary>();
            foreach (FunctionLibraryRecord entry in stored.Libraries)
            {
                FunctionLibrary? same = known.Libraries.GetValueOrDefault(entry.Name);
                if (same == null || !same.Source.AsSpan().SequenceEqual(entry.Code)) same = new FunctionLibrary(entry);
                libraries.Add(same);
            }
            FunctionCatalog catalog = new FunctionCatalog(stored.Epoch, libraries, Array.Empty<FunctionLibrary>());
            Keep(scope, catalog);
            return catalog;
        }

        /// <summary>
        /// Find a function and compile its library if this node has not used it yet. The caller has a script slot.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="catalog">Libraries of the scope.</param>
        /// <param name="name">Function name in any letter case.</param>
        /// <param name="limits">Limits.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The function, or null when there is none.</returns>
        /// <exception cref="CommandException">This node cannot load the library.</exception>
        internal async Task<ScriptDefinition?> FindAsync(string scope, FunctionCatalog catalog, string name, ScriptLimits limits, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(catalog);
            FunctionLibrary? library = catalog.Owner(name);
            if (library == null) return null;
            return (await CompiledAsync(scope, library, limits, token).ConfigureAwait(false)).Functions.GetValueOrDefault(name);
        }

        /// <summary>
        /// The compiled form of a library. The caller has a script slot.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="library">Library.</param>
        /// <param name="limits">Limits.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Compiled library.</returns>
        /// <exception cref="CommandException">This node cannot load the library.</exception>
        internal async Task<FunctionLibrary> CompiledAsync(string scope, FunctionLibrary library, ScriptLimits limits, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(library);
            if (library.Code != null) return library;
            FunctionLibrary? known = Cached(scope).Libraries.GetValueOrDefault(library.Name);
            if (known != null && known.Code != null && ReferenceEquals(known.Source, library.Source)) return known;

            FunctionLibrary compiled;
            try
            {
                compiled = await _Host.CompileLibraryAsync(library.Source, FunctionLibraryHeader.Parse(library.Source), limits, true, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                string reason = e.Message.StartsWith("ERR ", StringComparison.Ordinal) ? e.Message.Substring(4) : e.Message;
                throw new CommandException("ERR this node cannot load the function library '" + library.Name + "': " + reason);
            }
            lock (_Sync)
            {
                if (_Catalogs.TryGetValue(scope, out LinkedListNode<KeyValuePair<string, FunctionCatalog>>? node) && node.Value.Value.Libraries.GetValueOrDefault(library.Name) == library)
                    Set(scope, node.Value.Value.WithCompiled(compiled));
            }
            return compiled;
        }

        /// <summary>
        /// The libraries that this node last saw in a scope, without asking the store.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <returns>Catalog.</returns>
        internal FunctionCatalog Cached(string scope)
        {
            ArgumentNullException.ThrowIfNull(scope);
            lock (_Sync)
            {
                if (!_Catalogs.TryGetValue(scope, out LinkedListNode<KeyValuePair<string, FunctionCatalog>>? node)) return FunctionCatalog.Empty;
                _Recent.Remove(node);
                _Recent.AddLast(node);
                return node.Value.Value;
            }
        }

        /// <summary>
        /// Change the libraries of a scope. When another caller changes them meanwhile, the edit runs again on the result.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="edit">Gives the new catalog. It must not have side effects.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="CommandException">The edit is refused.</exception>
        internal async Task ChangeAsync(string scope, Func<FunctionCatalog, FunctionCatalog> edit, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(edit);
            // Callers of this node take turns, so that only other nodes can get in between.
            SemaphoreSlim turn = _Changing[(uint)scope.GetHashCode(StringComparison.Ordinal) % (uint)_Changing.Length];
            await turn.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await ChangeInTurnAsync(scope, edit, token).ConfigureAwait(false);
            }
            finally
            {
                turn.Release();
            }
        }

        /// <summary>
        /// Compile a library. The caller has a script slot.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <param name="limits">Limits.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Library.</returns>
        /// <exception cref="CommandException">The library is not valid.</exception>
        internal Task<FunctionLibrary> CompileAsync(byte[] source, ScriptLimits limits, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (source.Length > _Settings.MaxScriptBytes) throw TooLong(source.Length, _Settings.MaxScriptBytes);
            return _Host.CompileLibraryAsync(source, FunctionLibraryHeader.Parse(source), limits, false, token);
        }

        /// <summary>
        /// Compile the libraries of a <c>FUNCTION RESTORE</c>.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <param name="limits">Limits.</param>
        /// <param name="memory">Counts the libraries until the command has ended.</param>
        /// <param name="owner">Owner of that memory.</param>
        /// <param name="scope">Scope of the caller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Libraries, which have different names and functions.</returns>
        /// <exception cref="CommandException">The payload or a library is not valid.</exception>
        internal async Task<List<FunctionLibrary>> DecodeAsync(byte[] payload, ScriptLimits limits, ScriptReplyMemory memory, ScriptAdmission owner, string scope, CancellationToken token)
        {
            List<FunctionLibrary> libraries = new List<FunctionLibrary>();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            TimeSpan most = limits.MaxDuration < _RestoreDuration ? limits.MaxDuration : _RestoreDuration;
            long start = Stopwatch.GetTimestamp();
            long bytes = 0;
            foreach (byte[] source in FunctionPayload.Decode(payload, _Settings.MaxScriptBytes))
            {
                limits.MaxDuration = most - Stopwatch.GetElapsedTime(start);
                if (limits.MaxDuration <= TimeSpan.Zero) throw new CommandException("ERR FUNCTION RESTORE timeout: the libraries took longer than " + most.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms to load");
                string name = FunctionLibraryHeader.Parse(source).Name;
                if (!names.Add(name)) throw Exists(name);
                FunctionLibrary library = await CompileAsync(source, limits, token).ConfigureAwait(false);
                bytes += library.Size;
                if (bytes > _Settings.MaxCacheBytes) throw NoRoom();
                if (library.Size > owner.Memory.Capacity - owner.Memory.ReservedBytes) throw new CommandException("ERR the scripts of this node use too much memory to restore the libraries now; try again");
                memory.Add(owner, scope, library.Size);
                libraries.Add(library);
            }
            FunctionCatalog together = new FunctionCatalog(0, Array.Empty<FunctionLibrary>(), libraries);
            return libraries;
        }

        /// <summary>
        /// The error for a source that is too long.
        /// </summary>
        /// <param name="length">Its bytes.</param>
        /// <param name="limit">Most bytes.</param>
        /// <returns>Exception.</returns>
        internal static CommandException TooLong(long length, int limit)
        {
            return new CommandException("ERR the library has " + length + " bytes; the limit is " + limit + " (Resp.Scripting.MaxScriptBytes)");
        }

        /// <summary>
        /// Put back the libraries of a scope from the extent volume when the database does not know the scope, as after a loss of the
        /// metadata. Without this, the first change would overwrite their last copy.
        /// </summary>
        /// <param name="store">Stored libraries, which do not have the scope.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="scope">Script scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when there were any.</returns>
        internal static async Task<bool> RecoverAsync(IFunctionMethods store, IExtentStorageDriver storage, string scope, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(storage);
            FunctionLibraryManifest? kept = await storage.ReadFunctionManifestAsync(scope, token).ConfigureAwait(false);
            return kept != null && kept.Libraries.Count > 0 && await store.RebuildAsync(kept, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The error for a library name that is taken.
        /// </summary>
        /// <param name="name">Library name.</param>
        /// <returns>Exception.</returns>
        internal static CommandException Exists(string name)
        {
            return new CommandException("ERR Library '" + name + "' already exists");
        }

        /// <summary>
        /// The catalog after a <c>FUNCTION RESTORE</c>.
        /// </summary>
        /// <param name="catalog">Catalog before it.</param>
        /// <param name="libraries">Libraries of the payload.</param>
        /// <param name="policy">What happens with the existing ones.</param>
        /// <returns>New catalog.</returns>
        /// <exception cref="CommandException">A name is taken.</exception>
        internal static FunctionCatalog Restored(FunctionCatalog catalog, IReadOnlyList<FunctionLibrary> libraries, FunctionRestorePolicyEnum policy)
        {
            ArgumentNullException.ThrowIfNull(catalog);
            ArgumentNullException.ThrowIfNull(libraries);
            if (policy == FunctionRestorePolicyEnum.Flush) return new FunctionCatalog(catalog.Epoch + 1, Array.Empty<FunctionLibrary>(), libraries);
            return catalog.With(libraries, policy == FunctionRestorePolicyEnum.Replace);
        }

        #endregion

        #region Private-Methods

        private async Task ChangeInTurnAsync(string scope, Func<FunctionCatalog, FunctionCatalog> edit, CancellationToken token)
        {
            for (int attempt = 0; attempt < _MaxAttempts; attempt++)
            {
                FunctionCatalog before = await CurrentAsync(scope, token).ConfigureAwait(false);
                if (before.Epoch == 0 && _Store != null && _Storage != null && await RecoverAsync(_Store, _Storage, scope, token).ConfigureAwait(false)) continue;
                FunctionCatalog after = edit(before);
                if (after.Bytes > _Settings.MaxCacheBytes && after.Bytes > before.Bytes) throw NoRoom();
                if (_Store == null)
                {
                    if (TryReplace(scope, before, after)) return;
                    continue;
                }

                List<string> removed = new List<string>();
                List<FunctionLibraryRecord> stored = new List<FunctionLibraryRecord>();
                foreach (string name in before.Libraries.Keys)
                {
                    if (!after.Libraries.ContainsKey(name)) removed.Add(name);
                }
                foreach (FunctionLibrary library in after.Libraries.Values)
                {
                    if (before.Libraries.GetValueOrDefault(library.Name) != library) stored.Add(ToRecord(library));
                }
                // The next use reads the result. Keeping it here as well could overtake a later change of another node.
                if (await _Store.ChangeAsync(scope, before.Epoch, removed, stored, (epoch, writeToken) => WriteManifestAsync(scope, epoch, after, writeToken), token).ConfigureAwait(false)) return;
                await Task.Delay(Random.Shared.Next(1, 5 * (attempt + 1)), token).ConfigureAwait(false);
            }
            throw new CommandException("ERR the function libraries are being changed by others; try again");
        }

        private CommandException NoRoom()
        {
            return new CommandException("ERR there is no room for another library; they may have " + _Settings.MaxCacheBytes + " bytes in all (Resp.Scripting.MaxCacheBytes)");
        }

        private static FunctionLibraryRecord ToRecord(FunctionLibrary library)
        {
            return new FunctionLibraryRecord { Name = library.Name, Code = library.Source, Size = library.Size, Functions = new List<string>(library.FunctionNames) };
        }

        // The database holds the lock of the scope meanwhile, so an older copy never replaces a newer one. If the commit fails after
        // this, the copy is one change ahead until the next change.
        private async Task WriteManifestAsync(string scope, long epoch, FunctionCatalog catalog, CancellationToken token)
        {
            if (_Storage == null) return;
            FunctionLibraryManifest manifest = new FunctionLibraryManifest { Scope = scope, Epoch = epoch };
            foreach (FunctionLibrary library in catalog.Libraries.Values) manifest.Libraries.Add(ToRecord(library));
            await _Storage.WriteFunctionManifestAsync(manifest, token).ConfigureAwait(false);
        }

        private bool TryReplace(string scope, FunctionCatalog before, FunctionCatalog after)
        {
            lock (_Sync)
            {
                FunctionCatalog now = _Catalogs.TryGetValue(scope, out LinkedListNode<KeyValuePair<string, FunctionCatalog>>? node) ? node.Value.Value : FunctionCatalog.Empty;
                if (now != before) return false;
                Set(scope, after);
                return true;
            }
        }

        private void Keep(string scope, FunctionCatalog catalog)
        {
            lock (_Sync)
            {
                Set(scope, catalog);
                // The store has them all, so this node may forget those of scopes that were not used for longest.
                while (_Bytes > _Settings.MaxCacheBytes * _CachedBytesFactor && _Recent.First != null && _Recent.First != _Recent.Last)
                {
                    KeyValuePair<string, FunctionCatalog> oldest = _Recent.First.Value;
                    _Recent.RemoveFirst();
                    _Catalogs.Remove(oldest.Key);
                    _Bytes -= oldest.Value.Bytes;
                }
            }
        }

        private void Set(string scope, FunctionCatalog catalog)
        {
            if (_Catalogs.Remove(scope, out LinkedListNode<KeyValuePair<string, FunctionCatalog>>? old))
            {
                _Recent.Remove(old);
                _Bytes -= old.Value.Value.Bytes;
            }
            _Catalogs[scope] = _Recent.AddLast(new KeyValuePair<string, FunctionCatalog>(scope, catalog));
            _Bytes += catalog.Bytes;
        }

        #endregion
    }
}
