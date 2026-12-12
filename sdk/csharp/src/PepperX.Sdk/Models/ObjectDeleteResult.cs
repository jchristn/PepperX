namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The outcome of an object delete. In an unversioned container a delete removes the object (version <c>null</c>);
    /// in a versioned container a delete without a version ID leaves a delete marker, and a delete with a version ID
    /// removes that version or marker permanently.
    /// </summary>
    public class ObjectDeleteResult
    {
        #region Public-Members

        /// <summary>True when the delete changed anything: a version was removed or a delete marker was created. False
        /// when the object did not exist.</summary>
        public bool Deleted { get; set; } = false;

        /// <summary>The version the delete names: the version removed, the delete marker created, or <c>"null"</c> in an
        /// unversioned container. Null when nothing was deleted.</summary>
        public string? VersionId { get; set; } = null;

        /// <summary>True when <see cref="VersionId"/> names a delete marker: one was created, or one was removed
        /// permanently.</summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>True when the delete created a delete marker (a delete without a version ID in a versioned
        /// container).</summary>
        public bool DeleteMarkerCreated { get; set; } = false;

        /// <summary>The version ID of the delete marker the delete created, or null.</summary>
        public string? DeleteMarkerVersionId { get; set; } = null;

        /// <summary>When a permanent delete removed the latest version and an older version became current again, that
        /// version's ID; otherwise null. Reported by the WebSocket API; the REST API does not carry it.</summary>
        public string? PromotedVersionId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a result that deleted nothing.
        /// </summary>
        public ObjectDeleteResult()
        {
        }

        #endregion
    }
}
