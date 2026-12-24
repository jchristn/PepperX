namespace PepperX.Core.Database
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Namespace methods (FILE_PROTOCOLS_PLAN.md FP3) a metadata driver offers beyond keys: names, links, and folders. Paths are
    /// keys without a trailing '/'; the empty path is the root. Implementations must be thread-safe.
    /// </summary>
    public interface INamespaceMethods
    {
        /// <summary>
        /// The live name at a path (a file, link, structured value, or folder), or null.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        Task<FsEntry?> LookupAsync(string containerId, string path, CancellationToken token = default);

        /// <summary>
        /// Whether a folder holds any live name.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Folder path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it has children.</returns>
        Task<bool> HasChildrenAsync(string containerId, string path, CancellationToken token = default);

        /// <summary>
        /// Give a file's object one more name (a hard link).
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="sourcePath">Path of the file.</param>
        /// <param name="targetPath">New name; its folder must exist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object ID.</returns>
        Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default);

        /// <summary>
        /// Remove one name of an object that has other names.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the name was removed; false when it is the object's last name (delete the object instead).</returns>
        Task<bool> UnlinkNameAsync(string containerId, string path, CancellationToken token = default);

        /// <summary>
        /// Record that the file at a path is a symbolic link to a target.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Path.</param>
        /// <param name="target">Link target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when marked.</returns>
        Task<bool> MarkSymlinkAsync(string containerId, string path, string target, CancellationToken token = default);
    }
}
