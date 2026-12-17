namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The function libraries that every node can run (<c>FUNCTION LOAD</c>). Each belongs to a script scope. A scope has an
    /// epoch, which grows with each change, so that a node knows when its copy is old.
    /// </summary>
    public interface IFunctionMethods
    {
        /// <summary>
        /// Read the epoch of a scope.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Epoch, 0 when the scope never had a library.</returns>
        Task<long> ReadEpochAsync(string scope, CancellationToken token = default);

        /// <summary>
        /// Read every library of a scope, with the epoch that they belong to.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Libraries.</returns>
        Task<FunctionLibrarySet> ReadAsync(string scope, CancellationToken token = default);

        /// <summary>
        /// Read the names of all scopes that have libraries.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Scopes.</returns>
        Task<List<string>> ReadScopesAsync(CancellationToken token = default);

        /// <summary>
        /// Change the libraries of a scope, unless another caller has changed them since <paramref name="expectedEpoch"/>.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="expectedEpoch">Epoch that the change is based on.</param>
        /// <param name="removed">Names of libraries to delete.</param>
        /// <param name="stored">Sources to store, by library name. They replace libraries of the same name.</param>
        /// <param name="beforeCommit">Runs before the change becomes visible, with the new epoch. No other change of the scope runs
        /// meanwhile. An exception undoes the change. Or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the epoch was another one. Nothing has changed then.</returns>
        Task<bool> ChangeAsync(string scope, long expectedEpoch, IReadOnlyCollection<string> removed, IReadOnlyDictionary<string, byte[]> stored, Func<long, CancellationToken, Task>? beforeCommit, CancellationToken token = default);
    }
}
