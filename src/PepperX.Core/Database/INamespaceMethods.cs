namespace PepperX.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;

    /// <summary>
    /// Namespace methods (archive/FILE_PROTOCOLS_PLAN.md FP3) a metadata driver offers beyond keys: names, links, and folders. Paths are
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
        /// <param name="maxNames">Most names the object may have with this one, or null for no limit. Checked in the link's own
        /// transaction, so links made at the same moment, on any controller, cannot pass it together (FP6.8).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object ID.</returns>
        /// <exception cref="PepperX.Core.Exceptions.PepperXException"><c>TooManyLinks</c>: the object already has <paramref name="maxNames"/> names.</exception>
        Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, long? maxNames, CancellationToken token = default);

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
        /// <summary>
        /// Whether <see cref="RenameAsync"/> moves a name in place (Durable mode). When false the caller renames key by key.
        /// </summary>
        bool RenamesInPlace { get; }

        /// <summary>
        /// Move a name (a file, link, structured value, or folder with everything under it) to a new path whose folder exists and
        /// which is free (FP3.6). One entry update; the moved objects keep their IDs.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="sourcePath">Path of the name.</param>
        /// <param name="targetPath">New path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry ID.</returns>
        Task<long> RenameAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default);

        /// <summary>
        /// Move a name over an existing target in one transaction (archive/FILE_PROTOCOLS_PLAN.md FP3.12, atomic rename with replace): the
        /// target goes (its last name deletes its object as a delete of its key does; a versioned container keeps its versions; a
        /// name of an object with other names goes alone) and the source takes its name, so no reader sees the target missing. A
        /// file replaces a file and a folder replaces an empty folder. Only where <see cref="RenamesInPlace"/>.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="sourcePath">Path of the name.</param>
        /// <param name="targetPath">Path of the target, which exists.</param>
        /// <param name="targetIsDirectory">Whether the target is a folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the target's removal did: the rows to reclaim, and a versioned container's delete marker.</returns>
        /// <exception cref="System.NotSupportedException">The driver renames key by key.</exception>
        Task<ExtentCurrentDeleteResult> RenameReplacingAsync(string containerId, string sourcePath, string targetPath, bool targetIsDirectory, CancellationToken token = default)
        {
            throw new System.NotSupportedException("This metadata driver renames key by key.");
        }

        /// <summary>
        /// The names of a folder after a name, in unsigned byte order (archive/FILE_PROTOCOLS_PLAN.md FP6.7).
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Folder path; empty for the root.</param>
        /// <param name="afterName">Name to start after, or null for the first.</param>
        /// <param name="prefix">Only names that start with this, or null.</param>
        /// <param name="skip">Names to pass over first.</param>
        /// <param name="maxResults">Most names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The names.</returns>
        Task<List<FsEntry>> ReadNamesAsync(string containerId, string path, string? afterName, string? prefix, long skip, int maxResults, CancellationToken token = default);

        /// <summary>
        /// Count the names of a folder.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Folder path; empty for the root.</param>
        /// <param name="prefix">Only names that start with this, or null.</param>
        /// <param name="afterName">Also count the names after this one; null counts all of them as after.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counts; zero when the folder does not exist.</returns>
        Task<FsEntryCount> CountNamesAsync(string containerId, string path, string? prefix, string? afterName, CancellationToken token = default);

        /// <summary>
        /// The stored spelling of a path in a case-insensitive container (F14): each part that names something is spelled as it was
        /// first written; the parts after the first that names nothing stay as given.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Path; a trailing '/' is kept.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The path as stored.</returns>
        Task<string> SpellingOfAsync(string containerId, string path, CancellationToken token = default);

        /// <summary>
        /// One page of a folder's names (FP3.7), in an order that is stable while the folder changes: the continuation token is
        /// the cookie of the last name returned, and a name added or removed meanwhile never moves the others.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Folder path; empty for the root.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="maxResults">Most names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        Task<EnumerationResult<FsEntry>> ReadDirectoryAsync(string containerId, string path, string? continuationToken, int maxResults, CancellationToken token = default);

        /// <summary>
        /// Live keys under a folder in byte order, after a key (exclusive), at most <paramref name="limit"/>.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="folderPrefix">Folder prefix ending in '/', or empty for the container.</param>
        /// <param name="afterKey">Exclusive starting key, or null.</param>
        /// <param name="limit">Most keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys.</returns>
        Task<List<string>> KeysUnderAsync(string containerId, string folderPrefix, string? afterKey, int limit, CancellationToken token = default);

        /// <summary>
        /// Every live name of an object in a container, as full keys in byte order (archive/FILE_PROTOCOLS_PLAN.md FP4.6): one for most
        /// objects, more for a file with hard links. Empty when the object has no name there.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys.</returns>
        Task<List<string>> NamesOfAsync(string containerId, long objectId, CancellationToken token = default);

        /// <summary>
        /// The path of an object's live name in a container (FP6: the filesystem API addresses objects by ID), built from the
        /// entry tree, so it is current even while a folder rename's stored keys are being rewritten. The container's root folder
        /// is the empty path. Null when the object has no live name in this container (it never existed, was removed, or
        /// belongs to another container). An object with several names (hard links) answers its oldest.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The path without a trailing '/', or null.</returns>
        Task<string?> PathOfAsync(string containerId, long objectId, CancellationToken token = default);

        /// <summary>
        /// The entry of an object at the path <see cref="PathOfAsync"/> gives, in one round trip. Null as there, and when the object has
        /// expired.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID; not the root folder's.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        Task<FsEntry?> FindAsync(string containerId, long objectId, CancellationToken token = default);

        /// <summary>
        /// The attributes of the container's root folder that differ from the container's defaults (archive/FILE_PROTOCOLS_PLAN.md
        /// FP3.12), or null when nothing changed them.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The attributes, or null.</returns>
        Task<FsRootAttributes?> ReadRootAttributesAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Change attributes of the container's root folder: each non-null property of <paramref name="update"/> (mode, owner,
        /// group, Windows attributes, access and modification times) replaces the stored value; the change time becomes
        /// <paramref name="nowUtc"/> and the change counter goes up by one.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="update">Attributes to change; <see cref="FsRootAttributes.ChangedUtc"/> and the counter are ignored.</param>
        /// <param name="nowUtc">The time of the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The attributes afterwards.</returns>
        Task<FsRootAttributes> UpdateRootAttributesAsync(string containerId, FsRootAttributes update, DateTime nowUtc, CancellationToken token = default);

        /// <summary>
        /// Record a change of the root folder's names (a name created, linked, removed, or renamed in it): its modification and
        /// change times become <paramref name="nowUtc"/> and its change counter goes up by one, as POSIX does for any folder.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="nowUtc">The time of the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task TouchRootAsync(string containerId, DateTime nowUtc, CancellationToken token = default);

        /// <summary>
        /// Record a change of the names in folders (archive/FILE_PROTOCOLS_PLAN.md FP12.2): each folder's modification time becomes
        /// <paramref name="nowUtc"/>, its change time moves forward, and its change counter goes up by one.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="folders">Folder paths without a trailing '/'; the empty path is the root.</param>
        /// <param name="chain">For changes that may have made the folders themselves: the folder above one that appeared in the last
        /// seconds changes too. Either way a folder that is gone (it went with its last name) stands for the nearest one that is
        /// left above it.</param>
        /// <param name="nowUtc">The time of the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task TouchFoldersAsync(string containerId, IReadOnlyCollection<string> folders, bool chain, DateTime nowUtc, CancellationToken token = default);

        /// <summary>
        /// When a name last changed in a folder that has no version row of its own (an implicit folder), or when the folder
        /// appeared. Null when the ID names no folder there.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">The folder's object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The time, or null.</returns>
        Task<DateTime?> ReadFolderTimeAsync(string containerId, long objectId, CancellationToken token = default);

        /// <summary>
        /// Whether a folder exists with no key of its own and no name under it: a file protocol removed its last name, and the folder
        /// stays (OQ10) and is due a key.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">Folder path, without a trailing '/'.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it is one.</returns>
        Task<bool> IsEmptyImplicitFolderAsync(string containerId, string path, CancellationToken token = default);

        /// <summary>
        /// How many of the folders above a new name appeared with it, counted from the nearest: 2 for the first key
        /// <c>a/b/c</c> of a container that has <c>x</c> only.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="path">The new name's path, without a trailing '/'.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count, 0 or more.</returns>
        Task<int> CountNewFoldersAsync(string containerId, string path, CancellationToken token = default);
    }
}
