namespace PepperX.Warden.Server.Routes
{
    using System;

    /// <summary>
    /// A management route refusing a request with a specific status and error code, for example 409
    /// <c>TenantHasContainers</c>. Route handlers throw it; <see cref="ManagementApi.HandleAsync"/> turns it into an
    /// <c>ErrorResponse</c>.
    /// </summary>
    public class ManagementException : Exception
    {
        /// <summary>
        /// HTTP status code.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Stable error code the dashboard localizes. Never null.
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// Extra details for the error body, or null.
        /// </summary>
        public object? Details { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="code">Error code.</param>
        /// <param name="message">Message.</param>
        /// <param name="details">Details, or null.</param>
        public ManagementException(int statusCode, string code, string message, object? details = null) : base(message)
        {
            StatusCode = statusCode;
            Code = String.IsNullOrEmpty(code) ? "Error" : code;
            Details = details;
        }
    }
}
