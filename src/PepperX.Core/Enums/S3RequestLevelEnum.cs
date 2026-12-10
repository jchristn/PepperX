namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a path-style S3 request addresses.
    /// </summary>
    public enum S3RequestLevelEnum
    {
        /// <summary>
        /// The service: the path is <c>/</c>.
        /// </summary>
        Service,

        /// <summary>
        /// A bucket: <c>/{bucket}</c> or <c>/{bucket}/</c>.
        /// </summary>
        Bucket,

        /// <summary>
        /// An object: <c>/{bucket}/{key}</c>.
        /// </summary>
        Object
    }
}
