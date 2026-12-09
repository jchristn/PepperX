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
    /// System administrators: emails unique and lowercase, passwords hashed per Q2, protected administrators cannot be
    /// deleted or renamed, and disabling one or changing its password revokes its sessions. Thread-safe.
    /// </summary>
    public class AdministratorService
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
        public AdministratorService(DatabaseDriverBase database, IdentityOptions? options = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Options = options ?? new IdentityOptions();
            _Decoy = PasswordHasher.Hash(Guid.NewGuid().ToString("N"), _Options.PasswordIterations);
        }

        /// <summary>
        /// Create an administrator.
        /// </summary>
        /// <param name="administrator">Administrator.</param>
        /// <param name="password">Plaintext password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The administrator.</returns>
        /// <exception cref="IdentityRuleException">A value is invalid, the account does not exist, or the email is
        /// taken.</exception>
        public async Task<Administrator> CreateAsync(Administrator administrator, string password, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(administrator);
            administrator.Email = IdentityRules.NormalizeEmail(administrator.Email);
            if (administrator.AccountId != null) IdentityRules.Found(await _Database.Accounts.ReadAsync(administrator.AccountId, token).ConfigureAwait(false), "Account");
            await RequireEmailFreeAsync(administrator.Email, null, token).ConfigureAwait(false);
            PasswordHash hash = IdentityRules.HashPassword(password, _Options);
            administrator.PasswordHash = hash.Hash;
            administrator.PasswordSalt = hash.Salt;
            administrator.PasswordAlgorithm = hash.Algorithm;
            return await _Database.Administrators.CreateAsync(administrator, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read an administrator.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The administrator.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<Administrator> ReadAsync(string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Administrators.ReadAsync(id, token).ConfigureAwait(false), "Administrator");
        }

        /// <summary>
        /// Enumerate administrators.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<Administrator>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Administrators.EnumerateAsync(query, token);
        }

        /// <summary>
        /// Update an administrator's names, email, telephone, additional data, and active flag.
        /// </summary>
        /// <param name="administrator">Administrator with the new values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The administrator.</returns>
        /// <exception cref="IdentityRuleException">It does not exist, a value is invalid, the email is taken, or a
        /// protected administrator would be renamed.</exception>
        public async Task<Administrator> UpdateAsync(Administrator administrator, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(administrator);
            Administrator existing = await ReadAsync(administrator.Id, token).ConfigureAwait(false);
            string email = IdentityRules.NormalizeEmail(administrator.Email);
            string first = (administrator.FirstName ?? String.Empty).Trim();
            string last = (administrator.LastName ?? String.Empty).Trim();
            bool renamed = !String.Equals(existing.Email, email, StringComparison.Ordinal) || !String.Equals(existing.FirstName, first, StringComparison.Ordinal) || !String.Equals(existing.LastName, last, StringComparison.Ordinal);
            if (existing.IsProtected && renamed) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected administrator cannot be renamed.");
            await RequireEmailFreeAsync(email, existing.Id, token).ConfigureAwait(false);
            bool disabling = existing.Active && !administrator.Active;
            existing.Email = email;
            existing.FirstName = first;
            existing.LastName = last;
            existing.Telephone = administrator.Telephone;
            existing.AdditionalData = administrator.AdditionalData;
            existing.Active = administrator.Active;
            Administrator updated = IdentityRules.Found(await _Database.Administrators.UpdateAsync(existing, token).ConfigureAwait(false), "Administrator");
            if (disabling) await _Database.Sessions.RevokeByAdministratorAsync(existing.Id, "Administrator disabled", token).ConfigureAwait(false);
            return updated;
        }

        /// <summary>
        /// Set an administrator's password and revoke its sessions.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="password">New password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist or the password is too short.</exception>
        public async Task SetPasswordAsync(string id, string password, CancellationToken token = default)
        {
            Administrator existing = await ReadAsync(id, token).ConfigureAwait(false);
            PasswordHash hash = IdentityRules.HashPassword(password, _Options);
            existing.PasswordHash = hash.Hash;
            existing.PasswordSalt = hash.Salt;
            existing.PasswordAlgorithm = hash.Algorithm;
            await _Database.Administrators.UpdateAsync(existing, token).ConfigureAwait(false);
            await _Database.Sessions.RevokeByAdministratorAsync(id, "Password changed", token).ConfigureAwait(false);
        }

        /// <summary>
        /// Check an email and password. Takes as long when the email is unknown as when the password is wrong.
        /// </summary>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The administrator when the password matches, otherwise null.</returns>
        public async Task<Administrator?> VerifyPasswordAsync(string? email, string? password, CancellationToken token = default)
        {
            Administrator? admin = String.IsNullOrWhiteSpace(email) ? null : await _Database.Administrators.ReadByEmailAsync(email.Trim().ToLowerInvariant(), token).ConfigureAwait(false);
            if (admin == null)
            {
                PasswordHasher.Verify(password ?? String.Empty, _Decoy.Hash, _Decoy.Salt, _Decoy.Algorithm);
                return null;
            }

            return PasswordHasher.Verify(password, admin.PasswordHash, admin.PasswordSalt, admin.PasswordAlgorithm) ? admin : null;
        }

        /// <summary>
        /// Delete an administrator and its sessions.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist or is protected.</exception>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            Administrator existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected administrator cannot be deleted.");
            await _Database.Administrators.DeleteAsync(id, token).ConfigureAwait(false);
        }

        private async Task RequireEmailFreeAsync(string email, string? self, CancellationToken token)
        {
            Administrator? other = await _Database.Administrators.ReadByEmailAsync(email, token).ConfigureAwait(false);
            if (other != null && !String.Equals(other.Id, self, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "The email address is already used by another administrator.");
        }
    }
}
