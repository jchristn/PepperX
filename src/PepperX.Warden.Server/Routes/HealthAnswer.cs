namespace PepperX.Warden.Server.Routes
{
    /// <summary>
    /// A health or readiness answer: the status code and the report to serialize.
    /// </summary>
    public sealed class HealthAnswer
    {
        /// <summary>
        /// HTTP status code: 200 or 503.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Report body.
        /// </summary>
        public object Body { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <param name="body">Report body.</param>
        public HealthAnswer(int statusCode, object body)
        {
            StatusCode = statusCode;
            Body = body;
        }
    }
}
