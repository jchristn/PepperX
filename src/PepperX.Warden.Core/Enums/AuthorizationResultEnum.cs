namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Outcome of authorization (W5.9).
    /// </summary>
    public enum AuthorizationResultEnum
    {
        /// <summary>
        /// Authorization has not run.
        /// </summary>
        None,

        /// <summary>
        /// A permit matched and no deny did, or a bypass applied.
        /// </summary>
        Permitted,

        /// <summary>
        /// A deny matched.
        /// </summary>
        DeniedExplicit,

        /// <summary>
        /// Nothing matched.
        /// </summary>
        DeniedImplicit,

        /// <summary>
        /// The target does not exist in the caller's tenant.
        /// </summary>
        NotFound,

        /// <summary>
        /// The request's tenant or resource hints disagree.
        /// </summary>
        Conflict
    }
}
