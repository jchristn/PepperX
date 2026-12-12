namespace PepperX.Core.Enums
{
    /// <summary>
    /// A container's object versioning state, with the Amazon S3 state machine (D5): a container starts
    /// <see cref="Unversioned"/>, can be <see cref="Enabled"/> and <see cref="Suspended"/> any number of times, and
    /// once versioned can never return to <see cref="Unversioned"/>. Persisted by name.
    /// </summary>
    public enum ContainerVersioningStateEnum
    {
        /// <summary>
        /// The default. A key has exactly one addressable value; an overwrite or delete reclaims the previous one.
        /// Every object has version ID <c>null</c>.
        /// </summary>
        Unversioned,

        /// <summary>
        /// Every string write creates a new version with a generated version ID; the previous version becomes
        /// noncurrent. A delete without a version ID leaves a delete marker.
        /// </summary>
        Enabled,

        /// <summary>
        /// Versions already kept stay; new writes and deletes without a version ID produce the <c>null</c> version,
        /// replacing any existing <c>null</c> version of the key.
        /// </summary>
        Suspended
    }
}
