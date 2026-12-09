namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// The result of a container namespace operation (W7): create, delete, adoption, release, RESP index mapping, or
    /// RESP <c>SELECT</c> resolution.
    /// </summary>
    public sealed class ContainerOperationResult
    {
        /// <summary>
        /// Outcome.
        /// </summary>
        public ContainerOperationResultEnum Outcome { get; set; } = ContainerOperationResultEnum.Success;

        /// <summary>
        /// HTTP status code to answer with (201, 204, 200, 400, 401, 403, 404, 409, the node's code, 502, or 503).
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Stable error code for the reply (for example <c>ContainerExists</c>), or null on success.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Human-readable description. Never contains a backend name when the caller is a tenant.
        /// </summary>
        public string Message { get; set; } = String.Empty;

        /// <summary>
        /// The frontend name concerned, or null.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// The container record after the operation, or null (deleted, released, or never created).
        /// </summary>
        public FrontendContainer? Container { get; set; } = null;

        /// <summary>
        /// The RESP index mapped, for index operations, or null.
        /// </summary>
        public int? RespIndex { get; set; } = null;

        /// <summary>
        /// The authorization decision, when one was made.
        /// </summary>
        public AuthorizationDecision? Decision { get; set; } = null;

        /// <summary>
        /// The node's answer to the last backend call, or null. Its body carries backend names and must be rewritten
        /// before a tenant sees it.
        /// </summary>
        public BackendResult? Backend { get; set; } = null;

        /// <summary>
        /// Whether the outcome is <see cref="ContainerOperationResultEnum.Success"/>.
        /// </summary>
        public bool IsSuccess
        {
            get
            {
                return Outcome == ContainerOperationResultEnum.Success;
            }
        }

        /// <summary>
        /// A success.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <param name="container">Container, or null.</param>
        /// <param name="message">Description.</param>
        /// <returns>The result.</returns>
        public static ContainerOperationResult Ok(int statusCode, FrontendContainer? container, string message)
        {
            ContainerOperationResult result = new ContainerOperationResult();
            result.StatusCode = statusCode;
            result.Container = container;
            result.Name = container?.Name;
            result.Message = message;
            return result;
        }

        /// <summary>
        /// A failure.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="statusCode">Status code.</param>
        /// <param name="error">Stable error code.</param>
        /// <param name="message">Description.</param>
        /// <returns>The result.</returns>
        public static ContainerOperationResult Fail(ContainerOperationResultEnum outcome, int statusCode, string error, string message)
        {
            ContainerOperationResult result = new ContainerOperationResult();
            result.Outcome = outcome;
            result.StatusCode = statusCode;
            result.Error = error;
            result.Message = message;
            return result;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Outcome + " (" + StatusCode + ")" + (Error != null ? " " + Error : String.Empty) + ": " + Message;
        }
    }
}
