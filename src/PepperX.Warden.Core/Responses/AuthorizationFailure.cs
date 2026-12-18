namespace PepperX.Warden.Core.Responses
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// The details of an authorization denial (W5.9; <c>AUTHENTICATION.md</c>, Authorization Failure Response),
    /// carried in <see cref="ErrorResponse.Details"/>. It never lists the evaluated permissions; those go to the
    /// audit store.
    /// </summary>
    public class AuthorizationFailure
    {
        /// <summary>
        /// Error code for a denial.
        /// </summary>
        public const string DeniedCode = "AuthorizationDenied";

        /// <summary>
        /// Error code for a request without valid credentials (401), on every surface that answers JSON errors.
        /// </summary>
        public const string NotAuthenticatedCode = "NotAuthorized";

        /// <summary>
        /// Error code for a tenant conflict.
        /// </summary>
        public const string ConflictCode = "TenantConflict";

        /// <summary>
        /// Error code for a resource that does not exist for the caller.
        /// </summary>
        public const string NotFoundCode = "NotFound";

        /// <summary>
        /// Error code for a caller throttled after too many refusals (429).
        /// </summary>
        public const string ThrottledCode = "TooManyRequests";

        /// <summary>
        /// Short reason. Never null.
        /// </summary>
        public string Reason { get; set; } = String.Empty;

        /// <summary>
        /// What the request needed, as <c>resourceType:operationType</c> (camelCase, for example <c>tenant:admin</c>). Never null.
        /// </summary>
        public string RequiredPermission { get; set; } = String.Empty;

        /// <summary>
        /// The classified request type. Never null.
        /// </summary>
        public string RequestType { get; set; } = String.Empty;

        /// <summary>
        /// Result: <c>DeniedExplicit</c>, <c>DeniedImplicit</c>, <c>NotFound</c>, or <c>Conflict</c>.
        /// </summary>
        public AuthorizationResultEnum Result { get; set; } = AuthorizationResultEnum.DeniedImplicit;

        /// <summary>
        /// The tenant, when determined, or null.
        /// </summary>
        public string? TenantGuid { get; set; } = null;

        /// <summary>
        /// The target resource, when determined, or null.
        /// </summary>
        public string? ResourceGuid { get; set; } = null;

        /// <summary>
        /// Build the error body for a denial.
        /// </summary>
        /// <param name="context">The request.</param>
        /// <param name="scope">The operation.</param>
        /// <param name="decision">The denial.</param>
        /// <returns>The error body. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static ErrorResponse Build(RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(decision);
            string code = decision.Result == AuthorizationResultEnum.Conflict ? ConflictCode : decision.Result == AuthorizationResultEnum.NotFound ? NotFoundCode : DeniedCode;
            string message = decision.Result == AuthorizationResultEnum.Conflict ? "The request names more than one tenant." : "The request is not permitted.";
            if (decision.IsThrottled)
            {
                code = ThrottledCode;
                message = "Too many refused requests; try again later.";
            }

            if (StatusCode(context, decision) == 401)
            {
                code = NotAuthenticatedCode;
                message = "Authentication is required.";
            }

            ErrorResponse error = new ErrorResponse(code, message, context.RequestId);
            error.TraceId = context.TraceId;
            AuthorizationFailure details = new AuthorizationFailure();
            details.Reason = decision.Reason;
            details.RequiredPermission = scope.RequiredPermission();
            details.RequestType = scope.RequestType;
            details.Result = decision.Result;
            details.TenantGuid = context.TenantId;
            details.ResourceGuid = context.Authorization.ResourceId;
            error.Details = details;
            return error;
        }

        /// <summary>
        /// The HTTP status for a denial: 403, 404 for <c>NotFound</c>, 400 for <c>Conflict</c>, 401 when the caller is
        /// not authenticated, 429 for a throttled caller.
        /// </summary>
        /// <param name="context">The request.</param>
        /// <param name="decision">The denial.</param>
        /// <returns>The status code.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static int StatusCode(RequestContext context, AuthorizationDecision decision)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(decision);
            if (decision.IsThrottled) return 429;
            if (decision.Result == AuthorizationResultEnum.NotFound) return 404;
            if (decision.Result == AuthorizationResultEnum.Conflict) return 400;
            if (!context.IsAuthenticated) return 401;
            return 403;
        }
    }
}
