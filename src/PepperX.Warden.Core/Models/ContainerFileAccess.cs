namespace PepperX.Warden.Core.Models
{
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Whether one container is offered to NFS and SMB clients, and whether they may change it (FP29.2). Both protocols are
    /// offered by default. It only takes away: the tenant's own settings and the caller's roles still decide. It says nothing
    /// about REST, S3, RESP, websockets, or MCP.
    /// </summary>
    public class ContainerFileAccess
    {
        /// <summary>
        /// Whether NFS clients can mount and use the container while the tenant offers NFS.
        /// </summary>
        public bool Nfs { get; set; } = true;

        /// <summary>
        /// Whether SMB clients can connect and use the container while the tenant offers SMB.
        /// </summary>
        public bool Smb { get; set; } = true;

        /// <summary>
        /// Whether every NFS and SMB client may only read, whatever its role.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Why an operation of a file protocol is refused in the container, whoever asks.
        /// </summary>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="operation">What the operation does.</param>
        /// <returns>The reason, or null when the container's settings allow it.</returns>
        public string? Refusal(ProtocolEnum protocol, OperationTypeEnum operation)
        {
            bool offered = protocol == ProtocolEnum.Nfs ? Nfs : Smb;
            if (!offered) return "the container is not offered over " + protocol.ToString().ToUpperInvariant();
            if (ReadOnly && operation != OperationTypeEnum.Read) return "the container is read-only for NFS and SMB";
            return null;
        }

        /// <summary>
        /// One line for audit records and logs.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            return "NFS " + (Nfs ? "on" : "off") + ", SMB " + (Smb ? "on" : "off") + (ReadOnly ? ", read-only" : ", read and write by role");
        }
    }
}
