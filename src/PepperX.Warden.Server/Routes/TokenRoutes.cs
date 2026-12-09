namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Security;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Token routes (W4.5): <c>POST /v1.0/token</c>, <c>POST /v1.0/token/refresh</c>, <c>GET /v1.0/token</c>,
    /// <c>GET /v1.0/token/details</c>, <c>DELETE /v1.0/token</c>, and <c>GET /v1.0/whoami</c>. The same handlers serve
    /// the REST data port once it exists (W14).
    /// </summary>
    public sealed class TokenRoutes
    {
        private readonly AuthenticationService _Auth;
        private readonly bool _IsTls;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="auth">Authentication service.</param>
        /// <param name="isTls">Whether the listener uses TLS.</param>
        /// <exception cref="ArgumentNullException"><paramref name="auth"/> is null.</exception>
        public TokenRoutes(AuthenticationService auth, bool isTls)
        {
            _Auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _IsTls = isTls;
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);
            server.Post("/v1.0/token", IssueAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Issue a session token: x-email and x-password (users name their tenant with x-tenant-guid or the host; without one the email is an administrator's), or x-access-key and x-secret-key for a SessionExchange or Hybrid credential.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Token issued"))
                .WithResponse(400, OpenApiResponseMetadata.Create("Malformed or conflicting request"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Authentication failed"))
                .WithResponse(429, OpenApiResponseMetadata.Create("Too many failed attempts")));
            server.Post("/v1.0/token/refresh", RefreshAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Replace the presented token with a new one for the same session; the old token stops working. Bounded by the session's maximum lifetime.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Token refreshed"))
                .WithResponse(401, OpenApiResponseMetadata.Create("No valid token")));
            server.Get("/v1.0/token", ValidateAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Validate the presented token: 200 when valid, otherwise 401.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Valid"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Invalid")));
            server.Get("/v1.0/token/details", DetailsAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Describe the presented token's principal, tenant, and expiry.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Details"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Invalid")));
            server.Delete("/v1.0/token", RevokeAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Revoke the presented token's session (log out).")
                .WithResponse(204, OpenApiResponseMetadata.Create("Revoked"))
                .WithResponse(401, OpenApiResponseMetadata.Create("No valid token")));
            server.Get("/v1.0/whoami", WhoAmIAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Describe the authenticated caller, with any scheme.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Caller"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Not authenticated")));
        }

        private async Task<object> IssueAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationRequest auth = ManagementRequestBuilder.Authentication(request.Http, _IsTls);
            TokenResult result = await _Auth.IssueTokenAsync(auth, context, request.CancellationToken).ConfigureAwait(false);
            if (result.Issue == null) return Failure(request, context, result.Outcome);
            return Token(result.Issue);
        }

        private async Task<object> RefreshAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationOutcome outcome = await AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue) return Failure(request, context, outcome);
            TokenResult result = await _Auth.RefreshAsync(context, request.CancellationToken).ConfigureAwait(false);
            if (result.Issue == null) return Failure(request, context, result.Outcome);
            return Token(result.Issue);
        }

        private async Task<object> ValidateAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationOutcome outcome = await AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue) return Failure(request, context, outcome);
            if (context.Authentication.SessionId == null) return Failure(request, context, Unauthenticated());
            return new { Valid = true };
        }

        private async Task<object> DetailsAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationOutcome outcome = await AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue) return Failure(request, context, outcome);
            if (context.Authentication.SessionId == null) return Failure(request, context, Unauthenticated());
            return await DescribeAsync(context, request).ConfigureAwait(false);
        }

        private async Task<object> RevokeAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationOutcome outcome = await AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue) return Failure(request, context, outcome);
            if (context.Authentication.SessionId == null) return Failure(request, context, Unauthenticated());
            await _Auth.RevokeAsync(context, "logout", request.CancellationToken).ConfigureAwait(false);
            request.Http.Response.StatusCode = 204;
            return null!;
        }

        private async Task<object> WhoAmIAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationOutcome outcome = await AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue) return Failure(request, context, outcome);
            if (!context.IsAuthenticated) return Failure(request, context, Unauthenticated());
            return await DescribeAsync(context, request).ConfigureAwait(false);
        }

        private async Task<AuthenticationOutcome> AuthenticateAsync(ApiRequest request, RequestContext context)
        {
            AuthenticationRequest auth = ManagementRequestBuilder.Authentication(request.Http, _IsTls);
            return await _Auth.AuthenticateAsync(auth, context, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<TokenDetailsResponse> DescribeAsync(RequestContext context, ApiRequest request)
        {
            AuthenticationContext a = context.Authentication;
            TokenDetailsResponse details = new TokenDetailsResponse();
            details.PrincipalType = a.PrincipalType?.ToString();
            details.PrincipalId = a.PrincipalId;
            details.Scheme = a.Scheme?.ToString();
            details.SessionId = a.SessionId;
            details.UserId = context.UserId;
            details.Email = a.User?.Email ?? a.Administrator?.Email;
            details.TenantId = context.TenantId;
            details.TenantName = a.Tenant?.Name;
            details.AccountId = a.Account?.Id;
            details.IsAdmin = context.IsAdmin;
            details.IsTenantAdmin = context.IsTenantAdmin;
            if (a.SessionId != null)
            {
                AuthSession? session = await _Auth.ReadSessionAsync(a.SessionId, request.CancellationToken).ConfigureAwait(false);
                if (session != null)
                {
                    details.ExpiresUtc = session.ExpiresUtc;
                    details.IssuedUtc = session.CreatedUtc;
                }
            }

            return details;
        }

        private static TokenResponse Token(TokenIssue issue)
        {
            TokenResponse response = new TokenResponse();
            response.Token = issue.Token;
            response.ExpiresUtc = issue.ExpiresUtc;
            response.SessionId = issue.Session.Id;
            response.PrincipalType = issue.Session.PrincipalType.ToString();
            response.TenantId = issue.Session.TenantId;
            return response;
        }

        private static AuthenticationOutcome Unauthenticated()
        {
            return new AuthenticationOutcome { StatusCode = 401, Message = "A session token is required." };
        }

        private static ErrorResponse Failure(ApiRequest request, RequestContext context, AuthenticationOutcome outcome)
        {
            request.Http.Response.StatusCode = outcome.StatusCode;
            if (outcome.RetryAfterSeconds != null) request.Http.Response.Headers.Add("Retry-After", outcome.RetryAfterSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string code;
            switch (outcome.StatusCode)
            {
                case 400:
                    code = "BadRequest";
                    break;
                case 404:
                    code = "NotFound";
                    break;
                case 429:
                    code = "TooManyRequests";
                    break;
                default:
                    code = "NotAuthorized";
                    break;
            }

            return new ErrorResponse(code, outcome.Message ?? "Authentication failed.", context.RequestId);
        }
    }
}
