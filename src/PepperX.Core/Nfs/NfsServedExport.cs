namespace PepperX.Core.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// An export as the NFS frontend serves it: the stored export, its container, the object ID of its folder, and the key
    /// its filehandles carry.
    /// </summary>
    internal sealed class NfsServedExport
    {
        #region Internal-Members

        /// <summary>
        /// The stored export.
        /// </summary>
        internal NfsExport Export { get; }

        /// <summary>
        /// The export's container.
        /// </summary>
        internal Container Container { get; }

        /// <summary>
        /// Object ID of the exported folder (the container's root folder ID for a root export).
        /// </summary>
        internal long RootObjectId { get; }

        /// <summary>
        /// The export path clients mount: <c>/</c> and the export name.
        /// </summary>
        internal string ExportPath { get; }

        /// <summary>
        /// The 8-byte key filehandles of this export carry.
        /// </summary>
        internal ulong HandleKey { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="export">Export.</param>
        /// <param name="container">Container.</param>
        /// <param name="handleKey">Filehandle key.</param>
        internal NfsServedExport(NfsExport export, Container container, ulong handleKey)
        {
            Export = export ?? throw new ArgumentNullException(nameof(export));
            Container = container ?? throw new ArgumentNullException(nameof(container));
            RootObjectId = export.ObjectId > 0 ? export.ObjectId : container.RootObjectId;
            ExportPath = "/" + export.Name;
            HandleKey = handleKey;
        }

        #endregion
    }
}
