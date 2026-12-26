namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Credentials (W3.3): bound to one tenant and one owning user, keys generated here, the secret encrypted (D10)
    /// and returned once, rotation replaces the secret and revokes sessions, disabling revokes sessions, and protected
    /// credentials cannot be deleted or renamed. Thread-safe.
    /// </summary>
    public class CredentialService
    {
        private readonly DatabaseDriverBase _Database;
        private readonly SecretProtector _Protector;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="protector">Secret protector under <c>Auth.SecretEncryptionKey</c>.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public CredentialService(DatabaseDriverBase database, SecretProtector protector)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Protector = protector ?? throw new ArgumentNullException(nameof(protector));
        }

        /// <summary>
        /// Create a credential for a user in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="userId">Owning user, which must exist in the tenant.</param>
        /// <param name="name">Name.</param>
        /// <param name="authMode">How it authenticates.</param>
        /// <param name="expiresUtc">Expiry, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential and its secret, shown this once.</returns>
        /// <exception cref="IdentityRuleException">The user does not exist in the tenant or a value is invalid.</exception>
        public async Task<CredentialSecret> CreateAsync(string tenantId, string userId, string name, AuthModeEnum authMode, DateTime? expiresUtc = null, CancellationToken token = default)
        {
            IdentityRules.Found(await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false), "User");
            if (expiresUtc != null && expiresUtc.Value.ToUniversalTime() <= DateTime.UtcNow) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The expiry must be in the future.");
            string secret = CredentialKeys.NewSecretKey();
            Credential credential = new Credential();
            credential.TenantId = tenantId;
            credential.UserId = userId;
            credential.Name = IdentityRules.RequireName(name, "credential");
            credential.AccessKey = CredentialKeys.NewAccessKey();
            credential.SecretKeyEncrypted = _Protector.Protect(secret);
            credential.SecretKeyLast4 = CredentialKeys.Last4(secret);
            credential.AuthMode = authMode;
            credential.ExpiresUtc = expiresUtc?.ToUniversalTime();
            Credential created = await _Database.Credentials.CreateAsync(credential, token).ConfigureAwait(false);
            return new CredentialSecret(created, secret);
        }

        /// <summary>
        /// Read a credential in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant.</exception>
        public async Task<Credential> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Credentials.ReadAsync(tenantId, id, token).ConfigureAwait(false), "Credential");
        }

        /// <summary>
        /// Enumerate a tenant's credentials.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<Credential>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Credentials.EnumerateAsync(tenantId, query, token);
        }

        /// <summary>
        /// Enumerate one user's credentials.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<Credential>> EnumerateByUserAsync(string tenantId, string userId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Credentials.EnumerateByUserAsync(tenantId, userId, query, token);
        }

        /// <summary>
        /// Update a credential's name, mode, expiry, and active flag. Disabling it revokes its sessions.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="credential">Credential with the new values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant, a value is invalid, or a protected
        /// credential would be renamed.</exception>
        public async Task<Credential> UpdateAsync(string tenantId, Credential credential, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(credential);
            Credential existing = await ReadAsync(tenantId, credential.Id, token).ConfigureAwait(false);
            string name = IdentityRules.RequireName(credential.Name, "credential");
            if (existing.IsProtected && !String.Equals(existing.Name, name, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected credential cannot be renamed.");
            bool disabling = existing.Active && !credential.Active;
            existing.Name = name;
            existing.AuthMode = credential.AuthMode;
            existing.ExpiresUtc = credential.ExpiresUtc?.ToUniversalTime();
            existing.Active = credential.Active;
            Credential updated = IdentityRules.Found(await _Database.Credentials.UpdateAsync(existing, token).ConfigureAwait(false), "Credential");
            if (disabling) await _Database.Sessions.RevokeByCredentialAsync(tenantId, existing.Id, "Credential disabled", token).ConfigureAwait(false);
            return updated;
        }

        /// <summary>
        /// Replace a credential's secret and revoke its sessions. The access key is kept.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential and its new secret, shown this once.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant.</exception>
        public async Task<CredentialSecret> RotateAsync(string tenantId, string id, CancellationToken token = default)
        {
            Credential existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            string secret = CredentialKeys.NewSecretKey();
            existing.SecretKeyEncrypted = _Protector.Protect(secret);
            existing.SecretKeyLast4 = CredentialKeys.Last4(secret);
            Credential updated = IdentityRules.Found(await _Database.Credentials.UpdateAsync(existing, token).ConfigureAwait(false), "Credential");
            await _Database.Sessions.RevokeByCredentialAsync(tenantId, id, "Secret rotated", token).ConfigureAwait(false);
            return new CredentialSecret(updated, secret);
        }

        /// <summary>
        /// Compare a presented secret with a credential's, in constant time after decryption.
        /// </summary>
        /// <param name="credential">Credential.</param>
        /// <param name="presented">Presented secret.</param>
        /// <returns>True when they match.</returns>
        public bool VerifySecret(Credential credential, string? presented)
        {
            ArgumentNullException.ThrowIfNull(credential);
            string? stored = RevealSecret(credential);
            if (stored == null || presented == null) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored), Encoding.UTF8.GetBytes(presented));
        }

        /// <summary>
        /// Decrypt the NT hash of a user's SMB password (FP10.2a), for NTLMv2 verification. Never log or return it.
        /// </summary>
        /// <param name="user">User.</param>
        /// <returns>The hash, or null when the user has none or it does not decrypt.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="user"/> is null.</exception>
        public byte[]? RevealNtHash(User user)
        {
            ArgumentNullException.ThrowIfNull(user);
            string? text;
            if (String.IsNullOrEmpty(user.SmbPasswordEncrypted) || !_Protector.TryUnprotect(user.SmbPasswordEncrypted, out text) || String.IsNullOrEmpty(text)) return null;
            try
            {
                byte[] hash = Convert.FromBase64String(text);
                return hash.Length == UserService.NtHashBytes ? hash : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        /// Decrypt a credential's secret, for request-signature verification (W4.7, S3 SigV4). Never log or return it.
        /// </summary>
        /// <param name="credential">Credential.</param>
        /// <returns>The secret, or null when it does not decrypt under the current key.</returns>
        public string? RevealSecret(Credential credential)
        {
            ArgumentNullException.ThrowIfNull(credential);
            string? secret;
            return _Protector.TryUnprotect(credential.SecretKeyEncrypted, out secret) ? secret : null;
        }

        /// <summary>
        /// Delete a credential, its grants, and its sessions.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant or is protected.</exception>
        public async Task DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            Credential existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected credential cannot be deleted.");
            await _Database.Credentials.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }
    }
}
