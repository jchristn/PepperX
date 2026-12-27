namespace PepperX.Core.FileState
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;

    /// <summary>
    /// Shorthand for the services that change objects.
    /// </summary>
    internal static class CachingGrantExtensions
    {
        #region Internal-Methods

        /// <summary>
        /// Begin a change of a key (<see cref="CachingGrantService.BeginAsync(string, string, CancellationToken)"/>).
        /// </summary>
        /// <param name="db">Database driver.</param>
        /// <param name="containerId">Container.</param>
        /// <param name="key">Key; a folder's ends with a slash.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The change, to dispose after it commits and before it is answered; null when nothing can be cached.</returns>
        internal static ValueTask<CachingChange?> ChangingAsync(this IMetadataDatabaseDriver db, string containerId, string key, CancellationToken token)
        {
            CachingGrantService? caching = db.CachingGrants;
            return caching == null ? new ValueTask<CachingChange?>((CachingChange?)null) : caching.BeginAsync(containerId, key, token);
        }

        #endregion
    }
}
