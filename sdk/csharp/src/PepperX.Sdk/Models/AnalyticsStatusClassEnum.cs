namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The outcome class of a request.
    /// </summary>
    public enum AnalyticsStatusClassEnum
    {
        /// <summary>HTTP status below 400, or a RESP reply that is not an error.</summary>
        Success,

        /// <summary>HTTP 400 to 499, or a RESP error caused by the request.</summary>
        ClientError,

        /// <summary>HTTP 500 and up, RESP <c>-OOM</c>, or an unexpected server failure.</summary>
        ServerError
    }
}
