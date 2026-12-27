namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// A folder that exists only because names are under it (an implicit folder, archive/FILE_PROTOCOLS_PLAN.md F20, OQ10) and that a file
    /// protocol has seen: its object ID and times. It is no key, so no object listing shows it. The record goes when an object
    /// protocol removes the last name under the folder, and becomes the folder's own key when a file protocol does.
    /// </summary>
    internal sealed class MemoryFolder
    {
        #region Internal-Members

        /// <summary>
        /// Path, without a trailing '/'.
        /// </summary>
        internal string Path { get; set; }

        /// <summary>
        /// Object ID.
        /// </summary>
        internal long ObjectId { get; }

        /// <summary>
        /// When the folder appeared.
        /// </summary>
        internal DateTime CreatedUtc { get; }

        /// <summary>
        /// When a name under it last changed, or null for never since it appeared.
        /// </summary>
        internal DateTime? ChangedUtc { get; set; } = null;

        /// <summary>
        /// Bytes it counts as: 160, and its path twice over in UTF-16.
        /// </summary>
        internal long AccountedBytes
        {
            get
            {
                return 160L + (2L * Path.Length);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="path">Path, without a trailing '/'.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="createdUtc">When the folder appeared.</param>
        internal MemoryFolder(string path, long objectId, DateTime createdUtc)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            ObjectId = objectId;
            CreatedUtc = createdUtc;
        }

        #endregion
    }
}
