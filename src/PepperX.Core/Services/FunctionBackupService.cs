namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Storage;

    /// <summary>
    /// Reads function libraries for a backup and puts them back. It runs no Lua, so it also works in the command line tools.
    /// </summary>
    internal sealed class FunctionBackupService
    {
        #region Private-Members

        private const int _MaxAttempts = 20;

        private readonly IFunctionMethods _Functions;
        private readonly IExtentStorageDriver _Storage;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="functions">Stored libraries.</param>
        /// <param name="storage">Extent storage, which keeps a copy of them.</param>
        internal FunctionBackupService(IFunctionMethods functions, IExtentStorageDriver storage)
        {
            _Functions = functions ?? throw new ArgumentNullException(nameof(functions));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the libraries of every script scope.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Libraries by scope.</returns>
        internal async Task<List<FunctionLibraryManifest>> ReadAllAsync(CancellationToken token)
        {
            List<FunctionLibraryManifest> all = new List<FunctionLibraryManifest>();
            foreach (string scope in await _Functions.ReadScopesAsync(token).ConfigureAwait(false)) all.Add(await _Functions.ReadAsync(scope, token).ConfigureAwait(false));
            return all;
        }

        /// <summary>
        /// Restore libraries. Every scope is checked before the first one changes.
        /// </summary>
        /// <param name="manifests">Libraries by scope.</param>
        /// <param name="mode">What happens with the existing ones.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>How many libraries were stored.</returns>
        /// <exception cref="PepperXException">A name is taken (409).</exception>
        internal async Task<long> RestoreAsync(IReadOnlyList<FunctionLibraryManifest> manifests, FunctionRestoreModeEnum mode, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(manifests);
            if (mode == FunctionRestoreModeEnum.Skip) return 0;
            if (mode == FunctionRestoreModeEnum.Flush)
            {
                // Scopes that had no libraries when the backup was made end up without any.
                List<FunctionLibraryManifest> all = new List<FunctionLibraryManifest>(manifests);
                foreach (string scope in await _Functions.ReadScopesAsync(token).ConfigureAwait(false))
                {
                    if (!all.Exists(manifest => String.Equals(manifest.Scope, scope, StringComparison.Ordinal))) all.Add(new FunctionLibraryManifest { Scope = scope });
                }
                manifests = all;
            }
            foreach (FunctionLibraryManifest manifest in manifests)
            {
                if (await _Functions.ReadEpochAsync(manifest.Scope, token).ConfigureAwait(false) == 0) await FunctionService.RecoverAsync(_Functions, _Storage, manifest.Scope, token).ConfigureAwait(false);
            }
            foreach (FunctionLibraryManifest manifest in manifests) Merge(await _Functions.ReadAsync(manifest.Scope, token).ConfigureAwait(false), manifest, mode, new List<FunctionLibraryRecord>());

            long restored = 0;
            foreach (FunctionLibraryManifest manifest in manifests) restored += await RestoreScopeAsync(manifest, mode, token).ConfigureAwait(false);
            return restored;
        }

        #endregion

        #region Private-Methods

        private static FunctionLibraryManifest Merge(FunctionLibraryManifest current, FunctionLibraryManifest added, FunctionRestoreModeEnum mode, List<FunctionLibraryRecord> stored)
        {
            Dictionary<string, FunctionLibraryRecord> libraries = new Dictionary<string, FunctionLibraryRecord>(StringComparer.Ordinal);
            if (mode != FunctionRestoreModeEnum.Flush)
            {
                foreach (FunctionLibraryRecord library in current.Libraries) libraries[library.Name] = library;
            }
            foreach (FunctionLibraryRecord library in added.Libraries)
            {
                if (libraries.TryGetValue(library.Name, out FunctionLibraryRecord? existing))
                {
                    if (existing.Code.AsSpan().SequenceEqual(library.Code)) continue;
                    if (mode == FunctionRestoreModeEnum.Append) throw Conflict("Function library '" + library.Name + "' exists with other code.");
                }
                libraries[library.Name] = library;
                stored.Add(library);
            }

            FunctionLibraryManifest merged = new FunctionLibraryManifest { Scope = added.Scope };
            HashSet<string> functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FunctionLibraryRecord library in libraries.Values)
            {
                foreach (string function in library.Functions)
                {
                    if (!functions.Add(function)) throw Conflict("Two function libraries would have the function '" + function + "'.");
                }
                merged.Libraries.Add(library);
            }
            return merged;
        }

        private static PepperXException Conflict(string message)
        {
            return new PepperXException(ApiErrorEnum.Conflict, 409, message + " Nothing was restored. Set Functions to Replace, Flush, or Skip.");
        }

        private async Task<long> RestoreScopeAsync(FunctionLibraryManifest manifest, FunctionRestoreModeEnum mode, CancellationToken token)
        {
            for (int attempt = 0; attempt < _MaxAttempts; attempt++)
            {
                FunctionLibraryManifest current = await _Functions.ReadAsync(manifest.Scope, token).ConfigureAwait(false);
                List<FunctionLibraryRecord> stored = new List<FunctionLibraryRecord>();
                FunctionLibraryManifest merged = Merge(current, manifest, mode, stored);
                if (stored.Count == 0 && mode != FunctionRestoreModeEnum.Flush) return 0;

                HashSet<string> removed = new HashSet<string>(StringComparer.Ordinal);
                foreach (FunctionLibraryRecord library in current.Libraries) removed.Add(library.Name);
                foreach (FunctionLibraryRecord library in merged.Libraries) removed.Remove(library.Name);
                bool changed = await _Functions.ChangeAsync(manifest.Scope, current.Epoch, removed, stored, (epoch, writeToken) =>
                {
                    merged.Epoch = epoch;
                    return _Storage.WriteFunctionManifestAsync(merged, writeToken);
                }, token).ConfigureAwait(false);
                if (changed) return stored.Count;
            }
            throw new PepperXException(ApiErrorEnum.Conflict, 409, "The function libraries are being changed by others. Try again.");
        }

        #endregion
    }
}
