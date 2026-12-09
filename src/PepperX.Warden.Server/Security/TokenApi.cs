namespace PepperX.Warden.Server.Security
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// The token routes (W4.5) without a web server: <c>POST /v1.0/token</c>, <c>POST /v1.0/token/refresh</c>,
    /// <c>GET /v1.0/token</c>, <c>GET /v1.0/token/details</c>, <c>DELETE /v1.0/token</c>, and <c>GET /v1.0/whoami</c>.
    /// The management port's Watson routes and the REST data port's decision hook both call it. Thread-safe.
    /// </summary>
    public sealed class TokenApi
    {
        /// <summary>
        /// <c>/v1.0/token</c>.
        /// </summary>
        public const string TokenPath = "/v1.0/token";

        /// <summary>
        /// <c>/v1.0/token/refresh</c>.
        /// </summary>
        public const string RefreshPath = "/v1.0/token/refresh";

        /// <summary>
        /// <c>/v1.0/token/details</c>.
        /// </summary>
        public const string DetailsPath = "/v1.0/token/details";

        /// <summary>
        /// <c>/v1.0/whoami</c>.
        /// </summary>
        public const string WhoAmIPath = "/v1.0/whoami";

        private readonly AuthenticationService _Auth;
        private readonly EffectivePermissionResolver? _Permissions;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="auth">Authentication service.</param>
        /// <param name="permissions">Effective permission resolver for the <c>whoami</c> and <c>token/details</c> summary, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="auth"/> is null.</exception>
        public TokenApi(AuthenticationService auth, EffectivePermissionResolver? permissions = null)
        {
            _Auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _Permissions = permissions;
        }

        /// <summary>
        /// Whether a method and path name a token route.
        /// </summary>
        /// <param name="method">Method, uppercase.</param>
        /// <param name="path">Path without the query.</param>
        /// <returns>True for a token route.</returns>
        public static bool IsTokenRoute(string method, string path)
        {
            string p = Normalize(path);
            switch (method)
            {
                case "POST":
                    return p == TokenPath || p == RefreshPath;
                case "GET":
                    return p == TokenPath || p == DetailsPath || p == WhoAmIPath;
                case "DELETE":
                    return p == TokenPath;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Answer a token route.
        /// </summary>
        /// <param name="request">Authentication request (method and path set).</param>
        /// <param name="context">Request context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer, or null when the request is not a token route.</returns>
        public async Task<TokenApiResult?> HandleAsync(AuthenticationRequest request, RequestContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(context);
            string path = Normalize(request.Path);
            if (!IsTokenRoute(request.Method, path)) return null;

            if (request.Method == "POST" && path == TokenPath)
            {
                TokenResult issued = await _Auth.IssueTokenAsync(request, context, token).ConfigureAwait(false);
                return issued.Issue == null ? Failure(context, issued.Outcome) : Ok(Token(issued.Issue));
            }

            AuthenticationOutcome outcome = await _Auth.AuthenticateAsync(request, context, token).ConfigureAwait(false);
            if (!outcome.Continue) return Failure(context, outcome);
            bool hasSession = context.Authentication.SessionId != null;

            if (request.Method == "POST")
            {
                TokenResult refreshed = await _Auth.RefreshAsync(context, token).ConfigureAwait(false);
                return refreshed.Issue == null ? Failure(context, refreshed.Outcome) : Ok(Token(refreshed.Issue));
            }

            if (request.Method == "DELETE")
            {
                if (!hasSession) return Failure(context, SessionRequired());
                await _Auth.RevokeAsync(context, "logout", token).ConfigureAwait(false);
                return new TokenApiResult { StatusCode = 204 };
            }

            if (path == WhoAmIPath)
            {
                if (!context.IsAuthenticated) return Failure(context, SessionRequired());
                TokenDetailsResponse me = await DescribeAsync(context, token).ConfigureAwait(false);
                await SummarizeAsync(context, me, token).ConfigureAwait(false);
                return Ok(me);
            }

            if (!hasSession) return Failure(context, SessionRequired());
            if (path == DetailsPath)
            {
                TokenDetailsResponse details = await DescribeAsync(context, token).ConfigureAwait(false);
                await SummarizeAsync(context, details, token).ConfigureAwait(false);
                return Ok(details);
            }

            return Ok(new TokenValidResponse());
        }

        private async Task<TokenDetailsResponse> DescribeAsync(RequestContext context, CancellationToken token)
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
                AuthSession? session = await _Auth.ReadSessionAsync(a.SessionId, token).ConfigureAwait(false);
                if (session != null)
                {
                    details.ExpiresUtc = session.ExpiresUtc;
                    details.IssuedUtc = session.CreatedUtc;
                }
            }

            return details;
        }

        private async Task SummarizeAsync(RequestContext context, TokenDetailsResponse me, CancellationToken token)
        {
            AuthenticationContext a = context.Authentication;
            if (context.IsAdmin || context.IsTenantAdmin)
            {
                me.FullAccess = true;
                return;
            }

            if (_Permissions == null || a.Tenant == null || a.PrincipalType == null || a.PrincipalId == null) return;
            EffectivePermissionSet set = await _Permissions.ResolveAsync(a.Tenant.Id, a.PrincipalType.Value, a.PrincipalId, token).ConfigureAwait(false);
            me.FullAccess = set.FullAccess;
            foreach (EffectiveGrant grant in set.Grants)
            {
                PermissionSummary summary = new PermissionSummary();
                summary.Name = grant.PermissionName;
                summary.Type = grant.PermissionType.ToString();
                foreach (ResourceTypeEnum r in grant.ResourceTypes) summary.ResourceTypes.Add(r.ToString());
                foreach (OperationTypeEnum o in grant.OperationTypes) summary.OperationTypes.Add(o.ToString());
                summary.Scope = grant.ResourceScope.ToString();
                summary.ResourceId = grant.ResourceId;
                summary.Role = grant.RoleName;
                me.Permissions.Add(summary);
                if (grant.RoleName != null && !me.Roles.Contains(grant.RoleName)) me.Roles.Add(grant.RoleName);
            }
        }

        private static string Normalize(string? path)
        {
            if (String.IsNullOrEmpty(path)) return "/";
            string p = path.ToLowerInvariant();
            return p.Length > 1 && p.EndsWith("/", StringComparison.Ordinal) ? p.Substring(0, p.Length - 1) : p;
        }

        private static TokenApiResult Ok(object body)
        {
            return new TokenApiResult { StatusCode = 200, Body = body };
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

        private static AuthenticationOutcome SessionRequired()
        {
            return new AuthenticationOutcome { StatusCode = 401, Message = "A session token is required." };
        }

        private static TokenApiResult Failure(RequestContext context, AuthenticationOutcome outcome)
        {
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

            TokenApiResult result = new TokenApiResult();
            result.StatusCode = outcome.StatusCode;
            result.RetryAfterSeconds = outcome.RetryAfterSeconds;
            result.Body = new ErrorResponse(code, outcome.Message ?? "Authentication failed.", context.RequestId);
            return result;
        }
    }
}
