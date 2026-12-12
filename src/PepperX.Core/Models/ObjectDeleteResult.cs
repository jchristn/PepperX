namespace PepperX.Core.Models
{
    /// <summary>
    /// The outcome of an object delete, with what S3 reports for it (<c>x-amz-version-id</c>,
    /// <c>x-amz-delete-marker</c>, and the <c>DeleteObjects</c> result fields).
    /// </summary>
    public class ObjectDeleteResult
    {
        #region Public-Members

        /// <summary>
        /// True when the delete changed anything: a version was removed or a delete marker was created. False when
        /// there was nothing to delete.
        /// </summary>
        public bool Deleted { get; set; } = false;

        /// <summary>
        /// The version ID the delete names: for a delete with a version ID, the version removed; for a delete that
        /// created a delete marker, the marker's version ID; for a delete in an unversioned container, <c>"null"</c>
        /// (<see cref="Constants.NullVersionId"/>). Null when nothing was deleted.
        /// </summary>
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// True when the version that <see cref="VersionId"/> names is a delete marker: a marker was created, or a
        /// marker was permanently removed (S3 <c>x-amz-delete-marker: true</c>).
        /// </summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>
        /// True when the delete created a delete marker (a delete without a version ID in a versioned container).
        /// </summary>
        public bool DeleteMarkerCreated { get; set; } = false;

        /// <summary>
        /// The version ID of the delete marker the delete created, or null when none was created (S3
        /// <c>DeleteMarkerVersionId</c>).
        /// </summary>
        public string? DeleteMarkerVersionId { get; set; } = null;

        /// <summary>
        /// When a permanent delete removed the latest version and an older version became current again, that
        /// version's ID; otherwise null.
        /// </summary>
        public string? PromotedVersionId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a result that deleted nothing.
        /// </summary>
        public ObjectDeleteResult()
        {
        }

        /// <summary>
        /// The result of a delete in an unversioned container: the current object (version <c>"null"</c>) was removed,
        /// or there was nothing to delete.
        /// </summary>
        /// <param name="deleted">Whether an object was deleted.</param>
        /// <returns>Result.</returns>
        public static ObjectDeleteResult Unversioned(bool deleted)
        {
            return new ObjectDeleteResult
            {
                Deleted = deleted,
                VersionId = deleted ? Constants.NullVersionId : null
            };
        }

        #endregion
    }
}
