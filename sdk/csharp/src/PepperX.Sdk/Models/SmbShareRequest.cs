namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An SMB share to create, or the whole share to replace it with. An update replaces every field: a field left at
    /// its default takes that default.
    /// </summary>
    public class SmbShareRequest
    {
        #region Public-Members

        /// <summary>
        /// Share name, 1 to 80 characters, none of <c>\ / : * ? " &lt; &gt; |</c> or control characters, not ending in
        /// '.', space, or '$'; unique ignoring case. Null uses the container name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Container name. Must exist.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// A folder in the container, empty or null for the root. A missing folder is 404; a file is
        /// <see cref="NotADirectoryException"/>.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// 1 to 64 CIDR ranges, IPv4 or IPv6, that may connect.
        /// </summary>
        public List<string>? ClientNetworks { get; set; } = null;

        /// <summary>
        /// Whether clients can only read. Default false.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Accounts that may connect, each of which must exist; null (default) for every account. An empty list is
        /// refused.
        /// </summary>
        public List<string>? Accounts { get; set; } = null;

        /// <summary>
        /// What guest sessions may do. Saved even when <c>Smb.AllowGuest</c> is false, with a warning.
        /// </summary>
        public SmbGuestAccessEnum GuestAccess { get; set; } = SmbGuestAccessEnum.ReadWrite;

        /// <summary>
        /// Encryption the share asks for.
        /// </summary>
        public SmbEncryptionEnum Encryption { get; set; } = SmbEncryptionEnum.Preferred;

        /// <summary>
        /// Make every write durable before it is acknowledged. Default false.
        /// </summary>
        public bool WriteThroughAlways { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbShareRequest()
        {
        }

        #endregion
    }
}
