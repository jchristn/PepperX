namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// First-run bootstrap (W2.7, moved to W3; <c>BACKEND_ARCHITECTURE.md</c>, First-Boot Seeding): on an empty
    /// database, creates the default account, the protected system tenant, and a protected administrator, so a fresh
    /// install can be signed in to. Runs at every start and creates each record only when its table is empty and the
    /// record's fixed ID is absent, so it is idempotent, never recreates what an operator deleted on purpose, and two
    /// replicas starting together create each record once (the loser of the race finds the winner's record). Never logs
    /// a password. A tenant with the legacy ID <see cref="FirstRunOptions.LegacyTenantId"/> stands in for the default
    /// tenant. Thread-safe.
    /// </summary>
    public sealed class FirstRunSeeder
    {
        private const string _Header = "[FirstRunSeeder] ";
        private const string _Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        private readonly DatabaseDriverBase _Database;
        private readonly IdentityOptions _Identity;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="identity">Identity options (password hashing), or null for defaults.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public FirstRunSeeder(DatabaseDriverBase database, IdentityOptions? identity = null, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Identity = identity ?? new IdentityOptions();
            _Logging = logging;
        }

        /// <summary>
        /// Create whatever the first run still needs.
        /// </summary>
        /// <param name="options">What to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What this run created. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
        /// <exception cref="IdentityRuleException">A configured value is invalid (for example a password shorter than the
        /// minimum).</exception>
        public async Task<FirstRunResult> SeedAsync(FirstRunOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            FirstRunResult result = new FirstRunResult();
            EnumerationQuery one = new EnumerationQuery { MaxResults = 1 };

            if (await _Database.Accounts.ReadAsync(FirstRunOptions.AccountId, token).ConfigureAwait(false) == null
                && (await _Database.Accounts.EnumerateAsync(one, token).ConfigureAwait(false)).TotalRecords == 0)
            {
                Account account = new Account();
                account.Id = FirstRunOptions.AccountId;
                account.Name = options.AccountName;
                account.IsProtected = true;
                result.AccountCreated = await TryAsync(() => _Database.Accounts.CreateAsync(account, token), "account", token).ConfigureAwait(false);
            }

            bool accountExists = await _Database.Accounts.ReadAsync(FirstRunOptions.AccountId, token).ConfigureAwait(false) != null;
            if (await _Database.Tenants.ReadAsync(FirstRunOptions.LegacyTenantId, token).ConfigureAwait(false) != null)
            {
                // A database from an earlier release already has its system tenant under the old ID (and, since tenant
                // names are unique, the default name); a second system tenant is never created beside it.
                _Logging?.Info(_Header + "the system tenant " + FirstRunOptions.LegacyTenantId + " from an earlier release exists; the default tenant " + FirstRunOptions.TenantId + " is not created");
            }
            else if (await _Database.Tenants.ReadAsync(FirstRunOptions.TenantId, token).ConfigureAwait(false) == null
                && (await _Database.Tenants.EnumerateAsync(one, token).ConfigureAwait(false)).TotalRecords == 0)
            {
                Tenant tenant = new Tenant();
                tenant.Id = FirstRunOptions.TenantId;
                tenant.Name = options.TenantName;
                tenant.AccountId = accountExists ? FirstRunOptions.AccountId : null;
                tenant.IsProtected = true;
                result.TenantCreated = await TryAsync(() => _Database.Tenants.CreateAsync(tenant, token), "tenant", token).ConfigureAwait(false);
            }

            if (options.CreateAdministrator && await _Database.Administrators.ReadAsync(FirstRunOptions.AdministratorId, token).ConfigureAwait(false) == null
                && (await _Database.Administrators.EnumerateAsync(one, token).ConfigureAwait(false)).TotalRecords == 0)
            {
                string password = String.IsNullOrEmpty(options.AdministratorPassword) ? Generate(24) : options.AdministratorPassword;
                PasswordHash hash = IdentityRules.HashPassword(password, _Identity);
                Administrator admin = new Administrator();
                admin.Id = FirstRunOptions.AdministratorId;
                admin.AccountId = accountExists ? FirstRunOptions.AccountId : null;
                admin.FirstName = "Warden";
                admin.LastName = "Administrator";
                admin.Email = IdentityRules.NormalizeEmail(options.AdministratorEmail);
                admin.PasswordHash = hash.Hash;
                admin.PasswordSalt = hash.Salt;
                admin.PasswordAlgorithm = hash.Algorithm;
                admin.IsProtected = true;
                result.AdministratorCreated = await TryAsync(() => _Database.Administrators.CreateAsync(admin, token), "administrator", token).ConfigureAwait(false);
                if (result.AdministratorCreated)
                {
                    result.AdministratorEmail = admin.Email;
                    if (String.IsNullOrEmpty(options.AdministratorPassword)) result.GeneratedPassword = password;
                    if (String.Equals(password, FirstRunOptions.DefaultAdministratorPassword, StringComparison.Ordinal))
                    {
                        result.DefaultPassword = true;
                        _Logging?.Warn(_Header + "the bootstrap administrator " + admin.Email + " uses the default credentials; change the password before this server is reachable by others");
                    }
                }
            }

            if (result.AccountCreated || result.TenantCreated || result.AdministratorCreated)
            {
                await _Database.AuthzVersions.IncrementAsync(AuthzScopes.Global, token).ConfigureAwait(false);
            }

            return result;
        }

        /// <summary>
        /// Generate a random password from an unambiguous alphabet.
        /// </summary>
        /// <param name="length">Length, at least 16.</param>
        /// <returns>The password. Never null.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is below 16.</exception>
        public static string Generate(int length)
        {
            if (length < 16) throw new ArgumentOutOfRangeException(nameof(length), "A generated password has at least 16 characters.");
            char[] chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = _Alphabet[RandomNumberGenerator.GetInt32(_Alphabet.Length)];
            return new string(chars);
        }

        private async Task<bool> TryAsync<T>(Func<Task<T>> create, string what, CancellationToken token)
        {
            try
            {
                await create().ConfigureAwait(false);
                _Logging?.Info(_Header + "created the default " + what);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Another replica won the race (the fixed ID is unique), or the store refused; either way the next start
                // tries again only if the record is still missing.
                _Logging?.Warn(_Header + "the default " + what + " was not created: " + ex.GetType().Name + ": " + ex.Message);
                token.ThrowIfCancellationRequested();
                return false;
            }
        }
    }
}
