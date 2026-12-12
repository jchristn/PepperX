namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The versioning state of a container. A container starts <see cref="Unversioned"/>; once versioning has been
    /// enabled it can be suspended but never returned to <see cref="Unversioned"/>.
    /// </summary>
    public enum ContainerVersioningStateEnum
    {
        /// <summary>The default: an overwrite or a delete replaces the object and nothing is kept. Every object is
        /// version <c>null</c>.</summary>
        Unversioned,

        /// <summary>Every write creates a new version; an overwrite keeps the previous version as noncurrent and a delete
        /// without a version ID leaves a delete marker.</summary>
        Enabled,

        /// <summary>New writes get version <c>null</c> and replace any earlier <c>null</c> version; versions already kept
        /// stay.</summary>
        Suspended
    }
}
