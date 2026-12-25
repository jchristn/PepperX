namespace PepperX.Warden.Server.DataPlane.Smb
{
    /// <summary>
    /// Access mask bits of SMB CREATE ([MS-SMB2] 2.2.13.1) that Warden decides on.
    /// </summary>
    internal static class WardenSmbAccess
    {
        /// <summary>
        /// Bits that ask to change a file: write or append data, write attributes or extended attributes, write its security
        /// descriptor or owner, GENERIC_WRITE, and GENERIC_ALL.
        /// </summary>
        public const uint Write = 0x00000002 | 0x00000004 | 0x00000010 | 0x00000100 | 0x00040000 | 0x00080000 | 0x40000000 | 0x10000000;

        /// <summary>
        /// DELETE, which a client asks for to delete or to rename, and FILE_DELETE_CHILD.
        /// </summary>
        public const uint Delete = 0x00010000 | 0x00000040;

        /// <summary>
        /// Share access that holds nobody up: read, write, and delete.
        /// </summary>
        public const uint ShareAll = 0x00000007;
    }
}
