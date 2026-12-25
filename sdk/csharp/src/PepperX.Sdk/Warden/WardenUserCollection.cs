namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's users (<c>/v1.0/tenants/{tenantGuid}/users</c>). Only system administrators may set
    /// <see cref="WardenUserRequest.IsAdmin"/>; system administrators and the tenant's administrators
    /// (<see cref="WardenUser.IsTenantAdmin"/>) may set <see cref="WardenUserRequest.IsTenantAdmin"/>. Thread-safe.
    /// </summary>
    public sealed class WardenUserCollection : WardenCollection<WardenUser, WardenUserRequest>
    {
        #region Constructors-and-Factories

        internal WardenUserCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/users")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Nuke a user: delete it and everything it owns (credentials and their scope grants, sessions, role assignments
        /// and maps, and its request history). Audit records are kept and one <c>UserNuked</c> record is added. System
        /// administrators may nuke any user; a tenant administrator only users of its own tenant and never a user with
        /// <see cref="WardenUser.IsAdmin"/>. Protected users and the caller itself are refused.
        /// </summary>
        /// <param name="userId">User ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was deleted.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="userId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request: 403 for a caller that may not nuke this user, 404 for a missing
        /// user or another tenant's user, 409 <c>Protected</c> for a protected user.</exception>
        public Task<WardenUserNukeResult> NukeAsync(string userId, CancellationToken token = default)
        {
            return Transport.SendAsync<WardenUserNukeResult>(HttpMethod.Delete, ItemPath(userId) + "/nuke", null, token);
        }

        /// <summary>
        /// Revoke every session of a user.
        /// </summary>
        /// <param name="userId">User ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="userId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task RevokeSessionsAsync(string userId, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(userId) + "/sessions", null, token);
        }

        /// <summary>
        /// Set or replace a user's SMB password (administrators): 12 to 256 characters, and not the login password. Warden keeps
        /// an encrypted hash and never returns it. SMB sessions made with the password before it end.
        /// </summary>
        /// <param name="userId">User ID.</param>
        /// <param name="password">The new SMB password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The user, with <see cref="WardenUser.SmbPasswordSetUtc"/>.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="userId"/> or <paramref name="password"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request: 400 for a password out of range or equal to the login password.</exception>
        public Task<WardenUser> SetSmbPasswordAsync(string userId, string password, CancellationToken token = default)
        {
            if (System.String.IsNullOrEmpty(password)) throw new System.ArgumentNullException(nameof(password));
            Dictionary<string, string> body = new Dictionary<string, string> { { "password", password } };
            return Transport.SendAsync<WardenUser>(HttpMethod.Put, ItemPath(userId) + "/smb-password", body, token);
        }

        /// <summary>
        /// Remove a user's SMB password (administrators). SMB sessions made with it end. Removing none is not an error.
        /// </summary>
        /// <param name="userId">User ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="userId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task RemoveSmbPasswordAsync(string userId, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(userId) + "/smb-password", null, token);
        }

        /// <summary>
        /// The user's effective permissions (administrators, or the user itself).
        /// </summary>
        /// <param name="userId">User ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The effective permissions.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="userId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenEffectivePermissions> PermissionsAsync(string userId, CancellationToken token = default)
        {
            return Transport.SendAsync<WardenEffectivePermissions>(HttpMethod.Get, ItemPath(userId) + "/permissions", null, token);
        }

        #endregion
    }
}
