namespace PepperX.Core.Database.Interfaces
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;

    /// <summary>
    /// The keys the 0.7.0 migration renamed (archive/FILE_PROTOCOLS_PLAN.md F20).
    /// </summary>
    public interface IKeyRenameMethods
    {
        /// <summary>
        /// List renames, ordered by container then old key.
        /// </summary>
        /// <param name="query">Filters and page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        Task<EnumerationResult<KeyRename>> EnumerateAsync(KeyRenameQuery query, CancellationToken token = default);
    }
}
