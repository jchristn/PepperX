namespace PepperX.Core.Enums
{
    /// <summary>
    /// Outcome class of an analytics record. Values are stored in the <c>status_class</c> column of the
    /// analytics rollup tables, so they never change once assigned.
    /// </summary>
    public enum AnalyticsStatusClassEnum
    {
        /// <summary>
        /// The request succeeded (HTTP status below 400, a RESP reply that is not an error).
        /// </summary>
        Success = 0,

        /// <summary>
        /// The request failed because of the client (HTTP 400 to 499, most RESP error replies).
        /// </summary>
        ClientError = 1,

        /// <summary>
        /// The request failed because of the server (HTTP 500 and up, RESP <c>-OOM</c>, unexpected exceptions).
        /// </summary>
        ServerError = 2
    }
}
