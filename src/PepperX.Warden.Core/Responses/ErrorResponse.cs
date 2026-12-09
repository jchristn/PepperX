namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// The one error body Warden returns: <c>{ error, message, requestId, traceId, details? }</c>. <see cref="Error"/>
    /// is a stable code the dashboard localizes.
    /// </summary>
    public class ErrorResponse
    {
        /// <summary>
        /// Stable error code, for example <c>NotFound</c>. Never null.
        /// </summary>
        public string Error
        {
            get
            {
                return _Error;
            }
            set
            {
                _Error = value ?? "";
            }
        }

        /// <summary>
        /// Human-readable explanation. Never null.
        /// </summary>
        public string Message
        {
            get
            {
                return _Message;
            }
            set
            {
                _Message = value ?? "";
            }
        }

        /// <summary>
        /// The request ID. Null when none was assigned.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// The trace ID. Null when tracing is off.
        /// </summary>
        public string? TraceId { get; set; } = null;

        /// <summary>
        /// Optional structured details. Null when there are none.
        /// </summary>
        public object? Details { get; set; } = null;

        private string _Error = "";
        private string _Message = "";

        /// <summary>
        /// Instantiate an empty response.
        /// </summary>
        public ErrorResponse()
        {
        }

        /// <summary>
        /// Instantiate a response.
        /// </summary>
        /// <param name="error">Stable error code.</param>
        /// <param name="message">Explanation.</param>
        /// <param name="requestId">Request ID, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="error"/> is null or empty.</exception>
        public ErrorResponse(string error, string message, string? requestId)
        {
            if (String.IsNullOrEmpty(error)) throw new ArgumentNullException(nameof(error));
            _Error = error;
            _Message = message ?? "";
            RequestId = requestId;
        }
    }
}
