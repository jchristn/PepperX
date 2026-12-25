namespace PepperX.Core.Enums
{
    /// <summary>
    /// How an NFS export maps the AUTH_SYS identity of its clients (design/files/DX.md "NFS exports").
    /// </summary>
    public enum NfsSquashEnum
    {
        /// <summary>
        /// Root (uid 0) acts as the export's anonymous uid and gid; everyone else keeps their ids. The default.
        /// </summary>
        Root,

        /// <summary>
        /// Every client user acts as the export's anonymous uid and gid.
        /// </summary>
        All,

        /// <summary>
        /// Ids are taken as they are: root on a client acts as root in the export.
        /// </summary>
        None
    }
}
