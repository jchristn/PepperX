namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/containers/{containerGuid}/file-access</c> (FP29.2): how NFS and SMB clients
    /// may use the container. Fields left out keep their values.
    /// </summary>
    public class ContainerFileAccessRequest
    {
        /// <summary>
        /// Offer the container over NFS.
        /// </summary>
        public bool? Nfs { get; set; } = null;

        /// <summary>
        /// Offer the container over SMB.
        /// </summary>
        public bool? Smb { get; set; } = null;

        /// <summary>
        /// Let NFS and SMB clients only read, whatever their role.
        /// </summary>
        public bool? ReadOnly { get; set; } = null;
    }
}
