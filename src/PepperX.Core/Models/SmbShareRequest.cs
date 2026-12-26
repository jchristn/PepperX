namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Create or replace an SMB share (<c>POST</c> and <c>PUT /v1.0/admin/smb/shares</c>). A property left out takes its default.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SmbShareRequest
    {
        /// <summary>
        /// Share name: 1 to 80 characters, none of <c>\ / : * ? " &lt; &gt; |</c> or control characters, not ending in <c>.</c>,
        /// a space, or <c>$</c>. Defaults to the container name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Container name; must exist.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// A folder in the container; <c>""</c> (default) for the root.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// 1 to 64 CIDR ranges clients may connect from.
        /// </summary>
        public List<string>? ClientNetworks { get; set; } = null;

        /// <summary>
        /// Read-only for every session. Default false.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Accounts that may connect; null (default) for every account. An empty list is refused.
        /// </summary>
        public List<string>? Accounts { get; set; } = null;

        /// <summary>
        /// What guests may do. Default <see cref="SmbGuestAccessEnum.ReadWrite"/>.
        /// </summary>
        public SmbGuestAccessEnum GuestAccess { get; set; } = SmbGuestAccessEnum.ReadWrite;

        /// <summary>
        /// Encryption the share asks for. Default <see cref="SmbEncryptionEnum.Preferred"/>.
        /// </summary>
        public SmbEncryptionEnum Encryption { get; set; } = SmbEncryptionEnum.Preferred;

        /// <summary>
        /// Commit every write before replying (F22). Default false.
        /// </summary>
        public bool WriteThroughAlways { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbShareRequest()
        {
        }
    }
}
