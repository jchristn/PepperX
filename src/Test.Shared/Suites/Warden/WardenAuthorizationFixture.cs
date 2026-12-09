namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// A fresh identity database with the built-in roles seeded and an authorization stack (version monitor, cache,
    /// resolver, evaluator) over it. The monitor is not started; tests poll it explicitly or start it.
    /// </summary>
    public sealed class WardenAuthorizationFixture : IAsyncDisposable
    {
        /// <summary>
        /// The identity fixture (database and services).
        /// </summary>
        public WardenIdentityFixture Identity { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public AuthorizationOptions Options { get; }

        /// <summary>
        /// Version monitor.
        /// </summary>
        public AuthzVersionMonitor Monitor { get; }

        /// <summary>
        /// Cache.
        /// </summary>
        public AuthorizationCache Cache { get; }

        /// <summary>
        /// Resolver.
        /// </summary>
        public EffectivePermissionResolver Resolver { get; }

        /// <summary>
        /// Evaluator.
        /// </summary>
        public AuthorizationEvaluator Evaluator { get; }

        /// <summary>
        /// Driver.
        /// </summary>
        public DatabaseDriverBase Database
        {
            get
            {
                return Identity.Database;
            }
        }

        private WardenAuthorizationFixture(WardenIdentityFixture identity, AuthorizationOptions options)
        {
            Identity = identity;
            Options = options;
            Monitor = new AuthzVersionMonitor(identity.Database.AuthzVersions, options.VersionPollIntervalMs);
            Cache = new AuthorizationCache(options.CacheMaxEntries);
            Resolver = new EffectivePermissionResolver(identity.Database, options, Monitor, Cache);
            Evaluator = new AuthorizationEvaluator(Resolver);
        }

        /// <summary>
        /// Open a fixture on a fresh, seeded database.
        /// </summary>
        /// <param name="options">Options, or null for defaults.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenAuthorizationFixture> OpenAsync(AuthorizationOptions? options = null)
        {
            WardenIdentityFixture identity = await WardenIdentityFixture.OpenAsync().ConfigureAwait(false);
            await new BuiltInRoleSeeder(identity.Database).SeedAsync().ConfigureAwait(false);
            return new WardenAuthorizationFixture(identity, options ?? new AuthorizationOptions());
        }

        /// <summary>
        /// Make the monitor see every write so far (instead of waiting for a poll).
        /// </summary>
        /// <returns>A task.</returns>
        public Task SyncAsync()
        {
            return Monitor.PollAsync();
        }

        /// <summary>
        /// An authenticated request context for a user.
        /// </summary>
        /// <param name="user">User.</param>
        /// <param name="requestTenantId">The request's tenant.</param>
        /// <returns>The context.</returns>
        public static RequestContext ForUser(User user, string? requestTenantId)
        {
            RequestContext ctx = new RequestContext();
            ctx.TenantId = requestTenantId;
            ctx.Authentication.Result = AuthenticationResultEnum.Success;
            ctx.Authentication.PrincipalType = PrincipalTypeEnum.User;
            ctx.Authentication.PrincipalId = user.Id;
            ctx.Authentication.User = user;
            return ctx;
        }

        /// <summary>
        /// An authenticated request context for a credential.
        /// </summary>
        /// <param name="credential">Credential.</param>
        /// <param name="owner">Owning user, or null.</param>
        /// <param name="requestTenantId">The request's tenant.</param>
        /// <returns>The context.</returns>
        public static RequestContext ForCredential(Credential credential, User? owner, string? requestTenantId)
        {
            RequestContext ctx = new RequestContext();
            ctx.TenantId = requestTenantId;
            ctx.Authentication.Result = AuthenticationResultEnum.Success;
            ctx.Authentication.PrincipalType = PrincipalTypeEnum.Credential;
            ctx.Authentication.PrincipalId = credential.Id;
            ctx.Authentication.Credential = credential;
            ctx.Authentication.User = owner;
            return ctx;
        }

        /// <summary>
        /// An authenticated request context for an administrator.
        /// </summary>
        /// <param name="requestTenantId">The request's tenant, or null.</param>
        /// <returns>The context.</returns>
        public static RequestContext ForAdministrator(string? requestTenantId)
        {
            RequestContext ctx = new RequestContext();
            ctx.TenantId = requestTenantId;
            ctx.Authentication.Result = AuthenticationResultEnum.Success;
            ctx.Authentication.PrincipalType = PrincipalTypeEnum.Administrator;
            ctx.Authentication.Administrator = new Administrator();
            ctx.Authentication.PrincipalId = ctx.Authentication.Administrator.Id;
            return ctx;
        }

        /// <summary>
        /// Stop the monitor, close the driver, and drop the database.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            Monitor.Dispose();
            await Identity.DisposeAsync().ConfigureAwait(false);
        }
    }
}
