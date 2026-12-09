namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The outcome of authentication. Values travel as camelCase strings.
    /// </summary>
    public enum WardenAuthenticationResultEnum
    {
        /// <summary>
        /// None.
        /// </summary>
        None,

        /// <summary>
        /// Success.
        /// </summary>
        Success,

        /// <summary>
        /// Not found.
        /// </summary>
        NotFound,

        /// <summary>
        /// Inactive.
        /// </summary>
        Inactive,

        /// <summary>
        /// Invalid.
        /// </summary>
        Invalid,

        /// <summary>
        /// Conflict.
        /// </summary>
        Conflict
    }
}
