namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Routes;
    using PepperX.Warden.Server.Serialization;
    using PepperX.Warden.Server.Settings;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// A management-style web server on a free 127.0.0.1 port that serves <see cref="RequestHistoryRoutes"/>. Until
    /// W4's authentication exists, the <see cref="IdentityHeader"/> picks the caller: <c>a</c> (a user in
    /// <c>ten_a</c>), <c>a-admin</c> (a tenant administrator in <c>ten_a</c>), <c>b</c> (a user in <c>ten_b</c>), or
    /// <c>admin</c> (a system administrator). Without the header the request is unauthenticated.
    /// </summary>
    public sealed class TestRouteHost : IDisposable
    {
        /// <summary>
        /// Header naming the test identity.
        /// </summary>
        public const string IdentityHeader = "x-test-identity";

        /// <summary>
        /// Base URL, for example <c>http://127.0.0.1:12345</c>.
        /// </summary>
        public string BaseUrl { get; }

        private readonly Webserver _Server;

        /// <summary>
        /// Start the server.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="settings">Request history settings.</param>
        public TestRouteHost(DatabaseDriverBase database, WardenRequestHistorySettings settings)
        {
            int port = WardenTestPorts.Free();
            BaseUrl = "http://127.0.0.1:" + port;
            WebserverSettings webserverSettings = new WebserverSettings("127.0.0.1", port, false);
            _Server = new Webserver(webserverSettings, NotFoundAsync);
            _Server.Serializer = new WardenWatsonSerializer();
            _Server.Routes.PreRouting = PreRoutingAsync;
            new RequestHistoryRoutes(database, settings, ctx => ctx.Metadata as RequestContext).Register(_Server);
            _Server.Start();
        }

        /// <summary>
        /// Stop the server.
        /// </summary>
        public void Dispose()
        {
            _Server.Stop();
            _Server.Dispose();
        }

        private static Task PreRoutingAsync(HttpContextBase context)
        {
            context.Response.ContentType = "application/json";
            string? identity = context.Request.Headers.Get(IdentityHeader);
            if (identity == "a") context.Metadata = WardenTestContexts.User("ten_a", "usr_a");
            else if (identity == "a-admin") context.Metadata = WardenTestContexts.User("ten_a", "usr_a_admin", true);
            else if (identity == "b") context.Metadata = WardenTestContexts.User("ten_b", "usr_b");
            else if (identity == "admin") context.Metadata = WardenTestContexts.Administrator();

            // Stand-in for the server's PreRouting authorization (WardenServer), which these routes now rely on: the
            // test principals have no RBAC rows, so plain users are treated as holding RequestHistory Read only, and
            // the map's Delete rows need a bypass (system or tenant administrator). WardenManagement covers the real
            // gate end to end.
            RequestContext? caller = context.Metadata as RequestContext;
            OperationScope scope = OperationScopeMap.ClassifyManagement(context.Request.Method.ToString().ToUpperInvariant(), context.Request.Url.RawWithoutQuery, out _);
            if (caller != null && scope.IsMapped && scope.OperationType == OperationTypeEnum.Delete && !caller.IsAdmin && !caller.IsTenantAdmin)
            {
                context.Response.StatusCode = 403;
                return context.Response.Send("{\"error\":\"AuthorizationDenied\"}");
            }

            return Task.CompletedTask;
        }

        private static async Task NotFoundAsync(HttpContextBase context)
        {
            context.Response.StatusCode = 404;
            await context.Response.Send("{}").ConfigureAwait(false);
        }
    }
}
