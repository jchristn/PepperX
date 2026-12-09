namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Security.Cryptography;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// A fresh database on the selected provider with every identity service, using a low PBKDF2 iteration count so
    /// tests stay fast (verification always uses the stored count).
    /// </summary>
    public sealed class WardenIdentityFixture : IAsyncDisposable
    {
        /// <summary>
        /// Driver.
        /// </summary>
        public DatabaseDriverBase Database { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public IdentityOptions Options { get; } = new IdentityOptions { PasswordIterations = 1000 };

        /// <summary>
        /// Accounts.
        /// </summary>
        public AccountService Accounts { get; }

        /// <summary>
        /// Tenants.
        /// </summary>
        public TenantService Tenants { get; }

        /// <summary>
        /// Administrators.
        /// </summary>
        public AdministratorService Administrators { get; }

        /// <summary>
        /// Users.
        /// </summary>
        public UserService Users { get; }

        /// <summary>
        /// Credentials.
        /// </summary>
        public CredentialService Credentials { get; }

        /// <summary>
        /// Roles, permissions, and maps.
        /// </summary>
        public RoleService Roles { get; }

        /// <summary>
        /// Assignments and grants.
        /// </summary>
        public AssignmentService Assignments { get; }

        /// <summary>
        /// The database's settings, for opening a second driver on the same database (a second replica).
        /// </summary>
        public DatabaseSettings Settings
        {
            get
            {
                return _Settings;
            }
        }

        private readonly DatabaseSettings _Settings;

        private WardenIdentityFixture(DatabaseSettings settings, DatabaseDriverBase database)
        {
            _Settings = settings;
            Database = database;
            Accounts = new AccountService(database);
            Tenants = new TenantService(database);
            Administrators = new AdministratorService(database, Options);
            Users = new UserService(database, Options);
            Credentials = new CredentialService(database, new SecretProtector(RandomNumberGenerator.GetBytes(32)));
            Roles = new RoleService(database);
            Assignments = new AssignmentService(database);
        }

        /// <summary>
        /// Open a fixture on a fresh database.
        /// </summary>
        /// <returns>The fixture.</returns>
        public static async Task<WardenIdentityFixture> OpenAsync()
        {
            DatabaseSettings settings = WardenTestDatabase.NewSettings();
            DatabaseDriverBase database = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false);
            return new WardenIdentityFixture(settings, database);
        }

        /// <summary>
        /// Create a tenant.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The tenant.</returns>
        public Task<Tenant> TenantAsync(string name)
        {
            Tenant tenant = new Tenant();
            tenant.Name = name;
            return Tenants.CreateAsync(tenant);
        }

        /// <summary>
        /// Create a user.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <returns>The user.</returns>
        public Task<User> UserAsync(string tenantId, string email)
        {
            User user = new User();
            user.FirstName = "Test";
            user.LastName = "User";
            user.Email = email;
            return Users.CreateAsync(tenantId, user, "correct horse battery");
        }

        /// <summary>
        /// Create a live session for a user or credential.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User, or null.</param>
        /// <param name="credentialId">Credential, or null.</param>
        /// <returns>The session.</returns>
        public Task<AuthSession> SessionAsync(string? tenantId, string? userId, string? credentialId)
        {
            AuthSession session = new AuthSession();
            session.TenantId = tenantId;
            session.UserId = userId;
            session.CredentialId = credentialId;
            session.PrincipalType = credentialId != null ? PrincipalTypeEnum.Credential : PrincipalTypeEnum.User;
            session.AuthScheme = credentialId != null ? AuthSchemeEnum.AccessKeySecret : AuthSchemeEnum.PasswordHeaders;
            session.TokenId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            session.ExpiresUtc = DateTime.UtcNow.AddHours(1);
            return Database.Sessions.CreateAsync(session);
        }

        /// <summary>
        /// Close the driver and drop the database.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            await Database.DisposeAsync().ConfigureAwait(false);
            await WardenTestDatabase.DropAsync(_Settings).ConfigureAwait(false);
        }
    }
}
