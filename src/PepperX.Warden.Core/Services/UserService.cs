namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Tenant users: the tenant comes from the caller, emails are unique within a tenant and stored lowercase,
    /// passwords are hashed per Q2 and never returned, protected users cannot be deleted or renamed, and disabling a
    /// user or changing a password revokes the user's sessions and its credentials' sessions. Thread-safe.
    /// </summary>
    public class UserService
    {
        private readonly DatabaseDriverBase _Database;
        private readonly IdentityOptions _Options;
        private readonly PasswordHash _Decoy;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="options">Options; null for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public UserService(DatabaseDriverBase database, IdentityOptions? options = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Options = options ?? new IdentityOptions();
            _Decoy = PasswordHasher.Hash(Guid.NewGuid().ToString("N"), _Options.PasswordIterations);
        }

        /// <summary>
        /// Create a user in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context; overrides the record's.</param>
        /// <param name="user">User.</param>
        /// <param name="password">Plaintext password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The user.</returns>
        /// <exception cref="IdentityRuleException">The tenant does not exist, a value is invalid, or the email is
        /// taken in the tenant.</exception>
        public async Task<User> CreateAsync(string tenantId, User user, string password, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(user);
            IdentityRules.Found(await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false), "Tenant");
            user.TenantId = tenantId;
            user.Email = IdentityRules.NormalizeEmail(user.Email);
            user.FirstName = (user.FirstName ?? String.Empty).Trim();
            user.LastName = (user.LastName ?? String.Empty).Trim();
            await RequireEmailFreeAsync(tenantId, user.Email, null, token).ConfigureAwait(false);
            PasswordHash hash = IdentityRules.HashPassword(password, _Options);
            user.PasswordHash = hash.Hash;
            user.PasswordSalt = hash.Salt;
            user.PasswordAlgorithm = hash.Algorithm;
            return await _Database.Users.CreateAsync(user, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a user in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The user.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant.</exception>
        public async Task<User> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Users.ReadAsync(tenantId, id, token).ConfigureAwait(false), "User");
        }

        /// <summary>
        /// Enumerate a tenant's users.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<User>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Users.EnumerateAsync(tenantId, query, token);
        }

        /// <summary>
        /// Update a user's names, email, flags, and active flag. Disabling revokes the user's sessions.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="user">User with the new values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The user.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant, a value is invalid, the email is
        /// taken, or a protected user would be renamed.</exception>
        public async Task<User> UpdateAsync(string tenantId, User user, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(user);
            User existing = await ReadAsync(tenantId, user.Id, token).ConfigureAwait(false);
            string email = IdentityRules.NormalizeEmail(user.Email);
            string first = (user.FirstName ?? String.Empty).Trim();
            string last = (user.LastName ?? String.Empty).Trim();
            bool renamed = !String.Equals(existing.Email, email, StringComparison.Ordinal) || !String.Equals(existing.FirstName, first, StringComparison.Ordinal) || !String.Equals(existing.LastName, last, StringComparison.Ordinal);
            if (existing.IsProtected && renamed) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected user cannot be renamed.");
            await RequireEmailFreeAsync(tenantId, email, existing.Id, token).ConfigureAwait(false);
            bool disabling = existing.Active && !user.Active;
            existing.Email = email;
            existing.FirstName = first;
            existing.LastName = last;
            existing.IsAdmin = user.IsAdmin;
            existing.IsTenantAdmin = user.IsTenantAdmin;
            existing.Active = user.Active;
            User updated = IdentityRules.Found(await _Database.Users.UpdateAsync(existing, token).ConfigureAwait(false), "User");
            if (disabling) await RevokeAllAsync(tenantId, existing.Id, "User disabled", token).ConfigureAwait(false);
            return updated;
        }

        /// <summary>
        /// Set a user's password and revoke the user's sessions.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">User ID.</param>
        /// <param name="password">New password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">The user does not exist or the password is too short.</exception>
        public async Task SetPasswordAsync(string tenantId, string id, string password, CancellationToken token = default)
        {
            User existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            PasswordHash hash = IdentityRules.HashPassword(password, _Options);
            existing.PasswordHash = hash.Hash;
            existing.PasswordSalt = hash.Salt;
            existing.PasswordAlgorithm = hash.Algorithm;
            await _Database.Users.UpdateAsync(existing, token).ConfigureAwait(false);
            await RevokeAllAsync(tenantId, id, "Password changed", token).ConfigureAwait(false);
        }

        /// <summary>
        /// Check an email and password in a tenant. Takes as long when the email is unknown as when the password is
        /// wrong. Does not check the active flags; authentication (W4) does.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The user when the password matches, otherwise null.</returns>
        public async Task<User?> VerifyPasswordAsync(string tenantId, string? email, string? password, CancellationToken token = default)
        {
            User? user = null;
            if (!String.IsNullOrWhiteSpace(email) && !String.IsNullOrEmpty(tenantId))
            {
                user = await _Database.Users.ReadByEmailAsync(tenantId, email.Trim().ToLowerInvariant(), token).ConfigureAwait(false);
            }

            if (user == null)
            {
                PasswordHasher.Verify(password ?? String.Empty, _Decoy.Hash, _Decoy.Salt, _Decoy.Algorithm);
                return null;
            }

            return PasswordHasher.Verify(password, user.PasswordHash, user.PasswordSalt, user.PasswordAlgorithm) ? user : null;
        }

        /// <summary>
        /// Delete a user, its credentials, their grants and sessions, and its role assignments.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant or is protected.</exception>
        public async Task DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            User existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected user cannot be deleted.");
            await _Database.Users.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }

        private async Task RequireEmailFreeAsync(string tenantId, string email, string? self, CancellationToken token)
        {
            User? other = await _Database.Users.ReadByEmailAsync(tenantId, email, token).ConfigureAwait(false);
            if (other != null && !String.Equals(other.Id, self, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "The email address is already used in this tenant.");
        }

        private async Task RevokeAllAsync(string tenantId, string userId, string reason, CancellationToken token)
        {
            await _Database.Sessions.RevokeByUserAsync(tenantId, userId, reason, token).ConfigureAwait(false);
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = 1000;
            while (true)
            {
                EnumerationResult<Credential> page = await _Database.Credentials.EnumerateByUserAsync(tenantId, userId, query, token).ConfigureAwait(false);
                foreach (Credential c in page.Objects) await _Database.Sessions.RevokeByCredentialAsync(tenantId, c.Id, reason, token).ConfigureAwait(false);
                if (page.EndOfResults) break;
                query.ContinuationToken = page.ContinuationToken;
            }
        }
    }
}
