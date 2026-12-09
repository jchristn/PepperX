namespace PepperX.Warden.Core.Backend
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The result of one container call to a PepperX node (W7).
    /// </summary>
    public sealed class BackendResult
    {
        /// <summary>
        /// Outcome.
        /// </summary>
        public BackendOutcomeEnum Outcome { get; }

        /// <summary>
        /// HTTP status code from the node, or 0 when it did not answer.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Response body from the node (JSON, with backend names), or null. Never shown to tenants without rewriting.
        /// </summary>
        public string? Body { get; }

        /// <summary>
        /// Short description of a failure, or null. Never contains a secret.
        /// </summary>
        public string? Message { get; }

        /// <summary>
        /// Whether the outcome is <see cref="BackendOutcomeEnum.Success"/>.
        /// </summary>
        public bool IsSuccess
        {
            get
            {
                return Outcome == BackendOutcomeEnum.Success;
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="statusCode">HTTP status code, or 0.</param>
        /// <param name="body">Response body, or null.</param>
        /// <param name="message">Failure description, or null.</param>
        public BackendResult(BackendOutcomeEnum outcome, int statusCode, string? body = null, string? message = null)
        {
            Outcome = outcome;
            StatusCode = statusCode;
            Body = body;
            Message = message;
        }

        /// <summary>
        /// Classify an HTTP status code from a create or delete.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <param name="body">Response body, or null.</param>
        /// <returns>The result. Never null.</returns>
        public static BackendResult FromStatus(int statusCode, string? body)
        {
            if (statusCode >= 200 && statusCode < 300) return new BackendResult(BackendOutcomeEnum.Success, statusCode, body);
            if (statusCode == 404) return new BackendResult(BackendOutcomeEnum.NotFound, statusCode, body, "not found");
            if (statusCode == 409) return new BackendResult(BackendOutcomeEnum.Conflict, statusCode, body, "conflict");
            if (statusCode >= 400 && statusCode < 500) return new BackendResult(BackendOutcomeEnum.Rejected, statusCode, body, "rejected with " + statusCode);
            return new BackendResult(BackendOutcomeEnum.Unavailable, statusCode, body, "node answered " + statusCode);
        }

        /// <summary>
        /// An indefinite failure: no answer.
        /// </summary>
        /// <param name="message">Description.</param>
        /// <returns>The result. Never null.</returns>
        public static BackendResult Unreachable(string message)
        {
            return new BackendResult(BackendOutcomeEnum.Unavailable, 0, null, message ?? String.Empty);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Outcome + (StatusCode > 0 ? " (" + StatusCode + ")" : String.Empty);
        }
    }
}
