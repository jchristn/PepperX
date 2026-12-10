namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// A fresh database with identity and authentication services and a movable clock, for the authentication suite.
    /// Can open a second replica (driver and service) on the same database.
    /// </summary>
    public sealed class WardenAuthFixture : IAsyncDisposable
    {
        /// <summary>
        /// Identity services on the first replica.
        /// </summary>
        public WardenIdentityFixture Identity { get; }

        /// <summary>
        /// Token key.
        /// </summary>
        public byte[] TokenKey { get; } = RandomNumberGenerator.GetBytes(32);

        /// <summary>
        /// Secret key.
        /// </summary>
        public byte[] SecretKey { get; } = RandomNumberGenerator.GetBytes(32);

        /// <summary>
        /// Options.
        /// </summary>
        public AuthenticationOptions Options { get; } = new AuthenticationOptions();

        /// <summary>
        /// Current test time (UTC); the services read it.
        /// </summary>
        public DateTime Now { get; set; } = WholeSecond(DateTime.UtcNow);

        /// <summary>
        /// Credential service sharing the authentication service's secret key.
        /// </summary>
        public CredentialService Credentials { get; }

        /// <summary>
        /// Authentication on the first replica.
        /// </summary>
        public AuthenticationService Auth { get; }

        private static DateTime WholeSecond(DateTime utc)
        {
            return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        }

        private readonly List<DatabaseDriverBase> _Extra = new List<DatabaseDriverBase>();

        private WardenAuthFixture(WardenIdentityFixture identity)
        {
            Identity = identity;
            Options.AdminApiKeys = new List<string> { "admin-api-key-for-tests" };
            Credentials = new CredentialService(identity.Database, new SecretProtector(SecretKey));
            Auth = Build(identity.Database, null);
        }

        /// <summary>
        /// Open a fixture.
        /// </summary>
        /// <returns>The fixture.</returns>
        public static async Task<WardenAuthFixture> OpenAsync()
        {
            return new WardenAuthFixture(await WardenIdentityFixture.OpenAsync().ConfigureAwait(false));
        }

        /// <summary>
        /// Build an authentication service on a driver with this fixture's keys and clock.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="previousKeys">Previous token keys, or null.</param>
        /// <param name="currentKey">Current token key, or null for <see cref="TokenKey"/>.</param>
        /// <param name="keyCache">Access key cache (UT-05), or null for none.</param>
        /// <param name="limiter">Rate limiter, or null for an in-memory one.</param>
        /// <returns>The service.</returns>
        public AuthenticationService Build(DatabaseDriverBase database, IEnumerable<byte[]>? previousKeys, byte[]? currentKey = null, AccessKeyCache? keyCache = null, IRateLimiter? limiter = null)
        {
            return new AuthenticationService(
                database,
                new TokenCodec(currentKey ?? TokenKey, previousKeys),
                new CredentialService(database, new SecretProtector(SecretKey)),
                new UserService(database, Identity.Options),
                new AdministratorService(database, Identity.Options),
                Options,
                limiter,
                () => Now,
                null,
                keyCache);
        }

        /// <summary>
        /// Open a second driver on the same database (another replica).
        /// </summary>
        /// <returns>The driver; disposed with the fixture.</returns>
        public async Task<DatabaseDriverBase> ReplicaAsync()
        {
            DatabaseDriverBase driver = await WardenTestDatabase.OpenAsync(Identity.Settings).ConfigureAwait(false);
            _Extra.Add(driver);
            return driver;
        }

        /// <summary>
        /// Create an administrator with the test password.
        /// </summary>
        /// <param name="email">Email.</param>
        /// <returns>The administrator.</returns>
        public Task<Administrator> AdministratorAsync(string email)
        {
            Administrator admin = new Administrator();
            admin.FirstName = "Test";
            admin.LastName = "Admin";
            admin.Email = email;
            return Identity.Administrators.CreateAsync(admin, "correct horse battery");
        }

        /// <summary>
        /// Create a credential for a user.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">Owner.</param>
        /// <param name="mode">Mode.</param>
        /// <returns>The credential and its secret.</returns>
        public Task<CredentialSecret> CredentialAsync(string tenantId, string userId, AuthModeEnum mode)
        {
            return Credentials.CreateAsync(tenantId, userId, "test", mode);
        }

        /// <summary>
        /// A request on a surface with headers given as name, value pairs.
        /// </summary>
        /// <param name="protocol">Surface.</param>
        /// <param name="headers">Alternating names and values.</param>
        /// <returns>The request, over TLS.</returns>
        public static AuthenticationRequest Request(ProtocolEnum protocol, params string[] headers)
        {
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = protocol;
            request.IsTls = true;
            request.SourceIp = "10.0.0.1";
            request.Method = "GET";
            request.Path = "/v1.0/whoami";
            Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < headers.Length; i += 2) h[headers[i]] = headers[i + 1];
            request.Headers = h;
            return request;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            foreach (DatabaseDriverBase d in _Extra) await d.DisposeAsync().ConfigureAwait(false);
            await Identity.DisposeAsync().ConfigureAwait(false);
        }
    }
}
