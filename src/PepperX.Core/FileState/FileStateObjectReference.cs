namespace PepperX.Core.FileState
{
    using System;

    /// <summary>
    /// The object a protocol's file key names: a container and an object ID (archive/FILE_PROTOCOLS_PLAN.md "Identity"). Every row of
    /// file protocol state carries it when the key can be resolved, so state is found by object as well as by protocol key.
    /// </summary>
    public sealed class FileStateObjectReference
    {
        #region Public-Members

        /// <summary>
        /// Container identifier. Never null or empty.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Object ID within the cluster.
        /// </summary>
        public long ObjectId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null or empty.</exception>
        public FileStateObjectReference(string containerId, long objectId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ContainerId = containerId;
            ObjectId = objectId;
        }

        #endregion
    }
}
