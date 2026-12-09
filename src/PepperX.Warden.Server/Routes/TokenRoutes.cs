namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Security;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Token routes on the management port (W4.5), served by <see cref="TokenApi"/>. The REST data port serves the
    /// same routes through its decision hook.
    /// </summary>
    public sealed class TokenRoutes
    {
        private readonly TokenApi _Api;
        private readonly bool _IsTls;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Token API.</param>
        /// <param name="isTls">Whether the listener uses TLS.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public TokenRoutes(TokenApi api, bool isTls)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _IsTls = isTls;
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);
            server.Post(TokenApi.TokenPath, HandleAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Issue a session token: x-email and x-password (users name their tenant with x-tenant-guid or the host; without one the email is an administrator's), or x-access-key and x-secret-key for a SessionExchange or Hybrid credential.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Token issued"))
                .WithResponse(400, OpenApiResponseMetadata.Create("Malformed or conflicting request"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Authentication failed"))
                .WithResponse(429, OpenApiResponseMetadata.Create("Too many failed attempts")));
            server.Post(TokenApi.RefreshPath, HandleAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Replace the presented token with a new one for the same session; the old token stops working. Bounded by the session's maximum lifetime.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Token refreshed"))
                .WithResponse(401, OpenApiResponseMetadata.Create("No valid token")));
            server.Get(TokenApi.TokenPath, HandleAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Validate the presented token: 200 when valid, otherwise 401.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Valid"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Invalid")));
            server.Get(TokenApi.DetailsPath, HandleAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Describe the presented token's principal, tenant, and expiry.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Details"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Invalid")));
            server.Delete(TokenApi.TokenPath, HandleAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Revoke the presented token's session (log out).")
                .WithResponse(204, OpenApiResponseMetadata.Create("Revoked"))
                .WithResponse(401, OpenApiResponseMetadata.Create("No valid token")));
            server.Get(TokenApi.WhoAmIPath, HandleAsync, openApi => openApi
                .WithTag("Authentication")
                .WithDescription("Describe the authenticated caller, with any scheme.")
                .WithResponse(200, OpenApiResponseMetadata.Create("Caller"))
                .WithResponse(401, OpenApiResponseMetadata.Create("Not authenticated")));
        }

        private async Task<object> HandleAsync(ApiRequest request)
        {
            RequestContext context = ManagementRequestBuilder.Context(request.Http);
            AuthenticationRequest auth = ManagementRequestBuilder.Authentication(request.Http, _IsTls);
            TokenApiResult? result = await _Api.HandleAsync(auth, context, request.CancellationToken).ConfigureAwait(false);
            if (result == null)
            {
                request.Http.Response.StatusCode = 404;
                return null!;
            }

            request.Http.Response.StatusCode = result.StatusCode;
            if (result.RetryAfterSeconds != null) request.Http.Response.Headers.Add("Retry-After", result.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture));
            return result.Body!;
        }
    }
}
