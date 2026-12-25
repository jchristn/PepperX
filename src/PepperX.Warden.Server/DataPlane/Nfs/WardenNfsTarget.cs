namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// An object an NFS call is about: its frontend container, the node's view of it, and the caller.
    /// </summary>
    public sealed class WardenNfsTarget
    {
        /// <summary>
        /// The frontend container.
        /// </summary>
        public FrontendContainer Container { get; }

        /// <summary>
        /// The object as the node answered it.
        /// </summary>
        public FileObject Object { get; }

        /// <summary>
        /// Object ID in source identifiers: 0 for the container's root folder.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// The caller.
        /// </summary>
        public WardenNfsPrincipal Principal { get; }

        /// <summary>
        /// The source identifier.
        /// </summary>
        public string SourceId
        {
            get
            {
                return WardenNfsSourceId.ForObject(Container.Id, ObjectId);
            }
        }

        /// <summary>
        /// Whether the object is a folder.
        /// </summary>
        public bool IsDirectory
        {
            get
            {
                return Object.Kind == FileKindEnum.Directory;
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="obj">Object.</param>
        /// <param name="principal">Caller.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public WardenNfsTarget(FrontendContainer container, FileObject obj, WardenNfsPrincipal principal)
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
            Object = obj ?? throw new ArgumentNullException(nameof(obj));
            Principal = principal ?? throw new ArgumentNullException(nameof(principal));
            ObjectId = WardenNfsFileSystem.SourceObjectId(obj);
        }
    }
}
