namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// The S3 data plane's settings (<c>dataPlane.s3Protocol</c> in Warden's settings). Read with
    /// <see cref="WardenManagementClient.GetS3ProtocolSettingsAsync"/>; update with
    /// <see cref="WardenManagementClient.UpdateS3ProtocolSettingsAsync"/>, which sends only the properties that are not
    /// null. The whole section applies live.
    /// </summary>
    public class WardenS3ProtocolSettings
    {
        #region Public-Members

        /// <summary>
        /// Regions accepted in the SigV4 credential scope (default <c>us-west-1</c>), or null.
        /// </summary>
        public List<string>? Regions { get; set; } = null;

        /// <summary>
        /// Service accepted in the credential scope (default <c>s3</c>), or null.
        /// </summary>
        public string? Service { get; set; } = null;

        /// <summary>
        /// Allowed clock difference in seconds, 1 to 3600 (default 900), or null.
        /// </summary>
        public int? ClockSkewSeconds { get; set; } = null;

        /// <summary>
        /// Longest presigned URL lifetime (<c>X-Amz-Expires</c>) in seconds, 1 to 604800 (default 604800), or null.
        /// </summary>
        public int? MaxPresignedExpirySeconds { get; set; } = null;

        /// <summary>
        /// Listing response buffer limit in bytes (default 8 MiB), or null.
        /// </summary>
        public long? ListBufferLimitBytes { get; set; } = null;

        /// <summary>
        /// Error response buffer limit in bytes (default 64 KiB), or null.
        /// </summary>
        public long? ErrorBufferLimitBytes { get; set; } = null;

        /// <summary>
        /// <c>DeleteObjects</c> request body limit in bytes (default 4 MiB), or null.
        /// </summary>
        public long? DeleteObjectsBodyLimitBytes { get; set; } = null;

        /// <summary>
        /// Shared base domains for virtual-hosted requests (<c>{bucket}.{domain}</c>), normalized by Warden (lowercase, no
        /// leading <c>*.</c>, no trailing dot). An entry that is not a domain name is refused with <c>400 InvalidSettings</c>
        /// and the field <c>DataPlane.S3Protocol.BaseDomains</c> (<see cref="WardenException.FieldErrors"/>). An empty list
        /// clears them. Null leaves them unchanged.
        /// </summary>
        public List<string>? BaseDomains { get; set; } = null;

        /// <summary>
        /// Whether browser-based POST uploads are accepted (default true; false refuses them with <c>403 AccessDenied</c>),
        /// or null.
        /// </summary>
        public bool? PostObjectEnabled { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with every property null (an update that changes nothing).
        /// </summary>
        public WardenS3ProtocolSettings()
        {
        }

        #endregion
    }
}
