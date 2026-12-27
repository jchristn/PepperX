namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which client users an NFS export maps to the anonymous user (<see cref="NfsExport.AnonymousUid"/> and
    /// <see cref="NfsExport.AnonymousGid"/>).
    /// </summary>
    public enum NfsSquashEnum
    {
        /// <summary>
        /// No user is mapped: root on a client acts as root in the export. The node warns when an export is saved this
        /// way.
        /// </summary>
        None,

        /// <summary>
        /// Root (user 0) is mapped to the anonymous user; other users keep their IDs. The default.
        /// </summary>
        Root,

        /// <summary>
        /// Every user is mapped to the anonymous user.
        /// </summary>
        All
    }
}
