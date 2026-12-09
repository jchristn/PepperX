namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Stages of a proxied request for the <c>warden_request_duration_seconds</c> histogram's <c>stage</c> label (W6.6).
    /// </summary>
    public enum RequestStageEnum
    {
        /// <summary>
        /// Mapping the request to a request type and a resource and operation pair.
        /// </summary>
        Classify,

        /// <summary>
        /// Resolving the principal and tenant.
        /// </summary>
        Authenticate,

        /// <summary>
        /// Evaluating permissions.
        /// </summary>
        Authorize,

        /// <summary>
        /// Rewriting names on the way in and out.
        /// </summary>
        Rewrite,

        /// <summary>
        /// Waiting on the PepperX node.
        /// </summary>
        Backend
    }
}
