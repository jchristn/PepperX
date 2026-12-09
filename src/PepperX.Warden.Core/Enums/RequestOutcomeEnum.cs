namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Outcome label of the <c>warden_requests_total</c> counter (W6.6). The label value is the snake_case name.
    /// </summary>
    public enum RequestOutcomeEnum
    {
        /// <summary>
        /// Answered with a status below 400.
        /// </summary>
        Success,

        /// <summary>
        /// Refused by authentication (401).
        /// </summary>
        Unauthenticated,

        /// <summary>
        /// Refused by authorization (403, or 404 for another tenant's resource).
        /// </summary>
        Denied,

        /// <summary>
        /// Any other 4xx answer.
        /// </summary>
        ClientError,

        /// <summary>
        /// The node failed or could not be reached (502, 503, 504).
        /// </summary>
        BackendError,

        /// <summary>
        /// Any other 5xx answer.
        /// </summary>
        ServerError
    }
}
