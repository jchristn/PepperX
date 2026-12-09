namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The outcome of authorization. Values travel as camelCase strings.
    /// </summary>
    public enum WardenAuthorizationResultEnum
    {
        /// <summary>
        /// None.
        /// </summary>
        None,

        /// <summary>
        /// Permitted.
        /// </summary>
        Permitted,

        /// <summary>
        /// Denied explicit.
        /// </summary>
        DeniedExplicit,

        /// <summary>
        /// Denied implicit.
        /// </summary>
        DeniedImplicit,

        /// <summary>
        /// Not found.
        /// </summary>
        NotFound,

        /// <summary>
        /// Conflict.
        /// </summary>
        Conflict
    }
}
