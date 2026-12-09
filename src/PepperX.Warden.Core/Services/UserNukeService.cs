namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// The user nuke (decided by the user, 2026-12-09): deletes a user and everything the user owns, which is the user's
    /// credentials, the credentials' direct grants (credential scope assignments), every session of the user and of
    /// those credentials, the user's role assignments and legacy role maps, and the request history recorded for the
    /// user. Audit records about the user are kept (they are the record of what the user did), and containers the user
    /// created belong to the tenant and stay. Who may nuke: a system administrator, or a tenant administrator (a user
    /// with <c>IsTenantAdmin</c>) for users of their own tenant; RBAC grants do not count. Refused for a protected user,
    /// for the caller itself (or a credential's own owner), and, unless the caller is a system administrator, for a user
    /// with <c>IsAdmin</c>. Audited with counts. Thread-safe.
    /// </summary>
    public sealed class UserNukeService
    {
        private const string _Header = "[UserNuke] ";
        private readonly DatabaseDriverBase _Database;
        private readonly AuditService? _Audit;
        private readonly AuthzVersionMonitor? _Versions;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="audit">Audit service, or null to record nothing.</param>
        /// <param name="versions">Authorization version monitor to publish the change (W5.8), or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public UserNukeService(DatabaseDriverBase database, AuditService? audit = null, AuthzVersionMonitor? versions = null, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Audit = audit;
            _Versions = versions;
            _Logging = logging;
        }

        /// <summary>
        /// Nuke a user.
        /// </summary>
        /// <param name="caller">The authenticated request.</param>
        /// <param name="tenantId">The user's tenant.</param>
        /// <param name="userId">User ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was removed. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="caller"/> is null.</exception>
        /// <exception cref="IdentityRuleException">The user does not exist (<see cref="IdentityRuleEnum.NotFound"/>), is
        /// protected (<see cref="IdentityRuleEnum.Protected"/>), or the caller may not nuke it
        /// (<see cref="IdentityRuleEnum.Forbidden"/>).</exception>
        public async Task<UserNukeResult> NukeAsync(RequestContext caller, string tenantId, string userId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(caller);
            if (!AdminFlagPolicy.IsSystemAdministrator(caller) && !AdminFlagPolicy.IsTenantAdministratorOf(caller, tenantId))
            {
                throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "Only a system administrator, or a tenant administrator of this tenant, may nuke a user.");
            }

            User user = IdentityRules.Found(String.IsNullOrEmpty(tenantId) || String.IsNullOrEmpty(userId) ? null : await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false), "User");
            if (String.Equals(caller.UserId, user.Id, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "A caller cannot nuke itself.");
            if (user.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected user cannot be nuked.");
            string? refusal = AdminFlagPolicy.CheckChange(caller, user);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);

            UserNukeResult result = new UserNukeResult();
            result.TenantId = tenantId;
            result.UserId = user.Id;
            result.Email = user.Email;

            List<Credential> credentials = new List<Credential>();
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            while (true)
            {
                EnumerationResult<Credential> page = await _Database.Credentials.EnumerateByUserAsync(tenantId, user.Id, query, token).ConfigureAwait(false);
                credentials.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                query.ContinuationToken = page.ContinuationToken;
            }

            EnumerationQuery one = new EnumerationQuery { MaxResults = 1 };
            result.CredentialsDeleted = credentials.Count;
            result.SessionsDeleted = await _Database.Sessions.RevokeByUserAsync(tenantId, user.Id, "User nuked", token).ConfigureAwait(false);
            foreach (Credential credential in credentials)
            {
                result.SessionsDeleted += await _Database.Sessions.RevokeByCredentialAsync(tenantId, credential.Id, "User nuked", token).ConfigureAwait(false);
                result.CredentialScopeAssignmentsDeleted += (await _Database.CredentialScopeAssignments.EnumerateByCredentialAsync(tenantId, credential.Id, one, token).ConfigureAwait(false)).TotalRecords;
            }

            result.UserRoleAssignmentsDeleted = (await _Database.UserRoleAssignments.EnumerateByUserAsync(tenantId, user.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.UserRoleMapsDeleted = (await _Database.UserRoleMaps.EnumerateByUserAsync(tenantId, user.Id, one, token).ConfigureAwait(false)).TotalRecords;

            await _Database.Users.DeleteAsync(tenantId, user.Id, token).ConfigureAwait(false);
            RequestHistoryFilter history = new RequestHistoryFilter();
            history.UserId = user.Id;
            result.RequestHistoryDeleted = await _Database.RequestHistory.DeleteManyAsync(tenantId, history, token).ConfigureAwait(false);

            if (_Audit != null)
            {
                AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.UserNuked, caller);
                record.TenantId = tenantId;
                record.ResourceId = user.Id;
                record.ResourceType = EnumText.Of(ResourceTypeEnum.User);
                record.StatusCode = 200;
                record.StatusDescription = Describe(result);
                if (await _Audit.RecordAsync(record, token).ConfigureAwait(false)) result.AuditRecordId = record.Id;
            }

            if (_Versions != null)
            {
                try
                {
                    await _Versions.NotifyWriteAsync(tenantId, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "authorization version publish failed: " + ex.Message);
                }
            }

            _Logging?.Info(_Header + Describe(result));
            return result;
        }

        /// <summary>
        /// Summarize a result for logs and the audit record. Never contains a secret.
        /// </summary>
        /// <param name="result">Result.</param>
        /// <returns>The text. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
        public static string Describe(UserNukeResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            return "user " + result.UserId + " nuked in tenant " + result.TenantId
                + ": credentials " + result.CredentialsDeleted.ToString(CultureInfo.InvariantCulture)
                + ", credential scopes " + result.CredentialScopeAssignmentsDeleted.ToString(CultureInfo.InvariantCulture)
                + ", sessions " + result.SessionsDeleted.ToString(CultureInfo.InvariantCulture)
                + ", role assignments " + result.UserRoleAssignmentsDeleted.ToString(CultureInfo.InvariantCulture)
                + ", role maps " + result.UserRoleMapsDeleted.ToString(CultureInfo.InvariantCulture)
                + ", request history " + result.RequestHistoryDeleted.ToString(CultureInfo.InvariantCulture);
        }
    }
}
