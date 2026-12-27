namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// An open handle a file protocol host holds on an object (archive/FILE_PROTOCOLS_PLAN.md F26): an NFSv4 open (OpenNFS
    /// <c>RetainObjectAsync</c>) or an SMB handle (OpenCIFS <c>CreateAsync</c>). While any handle on an object remains, on any
    /// controller, removing the object's last name defers its deletion: reads and writes by object ID keep working until the
    /// last handle closes. Returned by <see cref="PepperX.Core.Services.FsHandleService.OpenAsync"/> and given back to
    /// <see cref="PepperX.Core.Services.FsHandleService.CloseAsync"/>.
    /// </summary>
    public sealed class FsOpenHandle
    {
        #region Public-Members

        /// <summary>
        /// Handle key, unique in the cluster (<c>hdl_</c> and an identifier).
        /// </summary>
        public string HandleKey { get; set; } = String.Empty;

        /// <summary>
        /// Container identifier of the object.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Object ID the handle holds.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Controller (node ID) that holds the handle; its instance lease keeps the handle counted.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// When the handle was opened, UTC.
        /// </summary>
        public DateTimeOffset OpenedUtc { get; set; } = DateTimeOffset.MinValue;

        #endregion
    }
}
