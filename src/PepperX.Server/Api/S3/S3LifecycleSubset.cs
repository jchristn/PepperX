namespace PepperX.Server.Api.S3
{
    /// <summary>
    /// The settings a lifecycle configuration maps onto.
    /// </summary>
    internal sealed class S3LifecycleSubset
    {
        /// <summary>
        /// NoncurrentVersionExpiration/NoncurrentDays.
        /// </summary>
        public int? NoncurrentDays { get; set; } = null;

        /// <summary>
        /// NoncurrentVersionExpiration/NewerNoncurrentVersions.
        /// </summary>
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>
        /// Expiration/ExpiredObjectDeleteMarker.
        /// </summary>
        public bool ExpiredObjectDeleteMarker { get; set; } = false;

        /// <summary>
        /// AbortIncompleteMultipartUpload/DaysAfterInitiation.
        /// </summary>
        public int? AbortDays { get; set; } = null;
    }
}
