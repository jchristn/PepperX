namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// POSIX uids and gids of users and credentials (archive/FILE_PROTOCOLS_PLAN.md FP9.3). Uids are unique within a tenant and
    /// allocated from the tenant's counter inside the configured range, skipping any an administrator set by hand. A user's
    /// gid is its own uid (a personal group) and a credential's gid is its owner's, unless an administrator set them. Ids
    /// are allocated when a user or credential is created through the management API, and on first NFS use for older
    /// records. Two replicas allocating for the same record at once keep the first one stored. Thread-safe.
    /// </summary>
    public class PosixIdService
    {
        private const int _MaxSkips = 1000;
        private readonly DatabaseDriverBase _Database;
        private readonly Func<PosixIdRange> _Range;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database.</param>
        /// <param name="range">Returns the allocation range; read on every allocation.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PosixIdService(DatabaseDriverBase database, Func<PosixIdRange> range)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Range = range ?? throw new ArgumentNullException(nameof(range));
        }

        /// <summary>
        /// A user's ids, allocated now when it has none.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ids.</returns>
        /// <exception cref="IdentityRuleException">The user does not exist, or the tenant's range is used up.</exception>
        public async Task<PosixIdentity> EnsureUserAsync(string tenantId, string userId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(userId);
            User user = await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "User not found.");
            if (user.PosixUid != null) return new PosixIdentity(user.PosixUid.Value, user.PosixGid ?? user.PosixUid.Value);
            long uid = await AllocateAsync(tenantId, token).ConfigureAwait(false);
            await _Database.PosixIds.ClaimUserAsync(tenantId, userId, uid, uid, token).ConfigureAwait(false);
            User? stored = await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false);
            if (stored?.PosixUid == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "User not found.");
            return new PosixIdentity(stored.PosixUid.Value, stored.PosixGid ?? stored.PosixUid.Value);
        }

        /// <summary>
        /// A credential's ids, allocated now when it has none (its owner's ids too).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ids.</returns>
        /// <exception cref="IdentityRuleException">The credential or its owner does not exist, or the tenant's range is used up.</exception>
        public async Task<PosixIdentity> EnsureCredentialAsync(string tenantId, string credentialId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(credentialId);
            Credential credential = await _Database.Credentials.ReadAsync(tenantId, credentialId, token).ConfigureAwait(false) ?? throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Credential not found.");
            if (credential.PosixUid != null && credential.PosixGid != null) return new PosixIdentity(credential.PosixUid.Value, credential.PosixGid.Value);
            PosixIdentity owner = await EnsureUserAsync(tenantId, credential.UserId, token).ConfigureAwait(false);
            long uid = credential.PosixUid ?? await AllocateAsync(tenantId, token).ConfigureAwait(false);
            await _Database.PosixIds.ClaimCredentialAsync(tenantId, credentialId, uid, owner.Gid, token).ConfigureAwait(false);
            Credential? stored = await _Database.Credentials.ReadAsync(tenantId, credentialId, token).ConfigureAwait(false);
            if (stored?.PosixUid == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Credential not found.");
            return new PosixIdentity(stored.PosixUid.Value, stored.PosixGid ?? owner.Gid);
        }

        /// <summary>
        /// Set a user's ids by hand. A null field keeps its value (allocating first when the user has none).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="uid">Uid, or null.</param>
        /// <param name="gid">Gid, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ids now.</returns>
        /// <exception cref="IdentityRuleException">An id is out of range, the uid belongs to another user or credential of
        /// the tenant, or the user does not exist.</exception>
        public async Task<PosixIdentity> SetUserAsync(string tenantId, string userId, long? uid, long? gid, CancellationToken token = default)
        {
            await CheckAsync(tenantId, userId, uid, gid, token).ConfigureAwait(false);
            PosixIdentity current = await EnsureUserAsync(tenantId, userId, token).ConfigureAwait(false);
            PosixIdentity next = new PosixIdentity(uid ?? current.Uid, gid ?? current.Gid);
            await _Database.PosixIds.SetUserAsync(tenantId, userId, next.Uid, next.Gid, token).ConfigureAwait(false);
            return next;
        }

        /// <summary>
        /// Set a credential's ids by hand. A null field keeps its value (allocating first when the credential has none).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="uid">Uid, or null.</param>
        /// <param name="gid">Gid, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ids now.</returns>
        /// <exception cref="IdentityRuleException">An id is out of range, the uid belongs to another user or credential of
        /// the tenant, or the credential does not exist.</exception>
        public async Task<PosixIdentity> SetCredentialAsync(string tenantId, string credentialId, long? uid, long? gid, CancellationToken token = default)
        {
            await CheckAsync(tenantId, credentialId, uid, gid, token).ConfigureAwait(false);
            PosixIdentity current = await EnsureCredentialAsync(tenantId, credentialId, token).ConfigureAwait(false);
            PosixIdentity next = new PosixIdentity(uid ?? current.Uid, gid ?? current.Gid);
            await _Database.PosixIds.SetCredentialAsync(tenantId, credentialId, next.Uid, next.Gid, token).ConfigureAwait(false);
            return next;
        }

        /// <summary>
        /// Check ids an administrator wants to set, before the record they are for exists or changes.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">The user or credential the ids are for, or null for a new one.</param>
        /// <param name="uid">Uid, or null.</param>
        /// <param name="gid">Gid, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="IdentityRuleException">An id is out of range or the uid is taken in the tenant.</exception>
        public async Task CheckAsync(string tenantId, string? id, long? uid, long? gid, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            if (uid != null && !PosixIdRange.Settable(uid.Value)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "posixUid must be " + PosixIdRange.Describe() + ".");
            if (gid != null && !PosixIdRange.Settable(gid.Value)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "posixGid must be " + PosixIdRange.Describe() + ".");
            if (uid != null)
            {
                string? holder = await _Database.PosixIds.UidHolderAsync(tenantId, uid.Value, id, token).ConfigureAwait(false);
                if (holder != null) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "posixUid " + uid.Value + " already belongs to " + holder + " in this tenant.");
            }
        }

        private async Task<long> AllocateAsync(string tenantId, CancellationToken token)
        {
            PosixIdRange range = _Range();
            for (int i = 0; i < _MaxSkips; i++)
            {
                long next = await _Database.PosixIds.NextAsync(tenantId, token).ConfigureAwait(false);
                long uid = range.First + next - 1;
                if (uid > range.Last || uid < range.First) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "The tenant has used every POSIX id from " + range.First + " to " + range.Last + " (Files.PosixIdFirst and Files.PosixIdLast).");
                if (uid == PosixIdRange.Nobody) continue;
                string? holder = await _Database.PosixIds.UidHolderAsync(tenantId, uid, null, token).ConfigureAwait(false);
                if (holder == null) return uid;
            }

            throw new IdentityRuleException(IdentityRuleEnum.Conflict, "No free POSIX id was found after " + _MaxSkips + " tries; ids set by hand fill this part of the range.");
        }
    }
}
