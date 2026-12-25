namespace PepperX.Warden.Core.Requests
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/credentials</c> (create) and <c>PUT .../credentials/{credentialGuid}</c>
    /// (update). On update a null field keeps its value; the owner and the keys never change (rotate for a new
    /// secret).
    /// </summary>
    public class CredentialRequest
    {
        /// <summary>
        /// Owning user; required on create. Ignored on update.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Name; required on create.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Authentication mode; null keeps it (<see cref="AuthModeEnum.Hybrid"/> on create).
        /// </summary>
        public AuthModeEnum? AuthMode { get; set; } = null;

        /// <summary>
        /// Expiry (UTC), or null for none. Create only.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it (true on create). Disabling revokes the credential's sessions.
        /// </summary>
        public bool? Active { get; set; } = null;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this credential creates, 1000 to 2147483646 and not 65534, unique in
        /// the tenant; null keeps it (allocated from Files.PosixIdFirst on create).
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid, 1000 to 2147483646 and not 65534; null keeps it (its owner's gid on create).
        /// </summary>
        public long? PosixGid { get; set; } = null;
    }
}
