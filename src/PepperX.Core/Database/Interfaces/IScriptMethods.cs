namespace PepperX.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The scripts that every node can run by their SHA-1 (<c>SCRIPT LOAD</c>, <c>EVAL</c>). Each belongs to a script scope: the
    /// empty one, or one for each tenant of PepperX.Warden.
    /// </summary>
    public interface IScriptMethods
    {
        /// <summary>
        /// Store a script, or record that it was used again.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="sha">SHA-1 of the source, in lowercase hexadecimal.</param>
        /// <param name="source">Source.</param>
        /// <param name="loaded">Whether it came from <c>SCRIPT LOAD</c>. Such a script stays until <see cref="FlushAsync"/>.</param>
        /// <param name="maxCached">Most other scripts to keep in the scope. Those unused for longest are deleted.</param>
        /// <param name="maxBytes">Most source bytes that loaded scripts of the scope may have, and the most that the others may.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the scope has no room for another loaded script; nothing was stored.</returns>
        Task<bool> StoreAsync(string scope, string sha, byte[] source, bool loaded, int maxCached, long maxBytes, CancellationToken token = default);

        /// <summary>
        /// Read a script and record that it was used.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="sha">SHA-1, in lowercase hexadecimal.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The source, or null when the scope has no such script.</returns>
        Task<byte[]?> ReadAsync(string scope, string sha, CancellationToken token = default);

        /// <summary>
        /// Which of some scripts exist.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="shas">SHA-1s, in lowercase hexadecimal.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Those that exist.</returns>
        Task<HashSet<string>> ExistingAsync(string scope, IReadOnlyCollection<string> shas, CancellationToken token = default);

        /// <summary>
        /// Delete every script of a scope.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FlushAsync(string scope, CancellationToken token = default);
    }
}
