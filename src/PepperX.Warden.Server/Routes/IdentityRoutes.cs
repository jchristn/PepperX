namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Users, credentials, sessions, and effective permission inspection of a tenant (W15.2). Authorization ran in
    /// PreRouting (admin-class, W5.7); these handlers add the record-level rules the map cannot express: the
    /// <c>IsAdmin</c> and <c>IsTenantAdmin</c> flag policy (<see cref="AdminFlagPolicy"/>), protected records, and the user
    /// nuke. Every write publishes the authorization version (W5.8) and is audited. Secrets appear only in the create and
    /// rotate answers. Thread-safe.
    /// </summary>
    public sealed class IdentityRoutes
    {
        private const string _UserTag = "Users";
        private const string _CredentialTag = "Credentials";
        private const string _SessionTag = "Sessions";
        private readonly ManagementApi _Api;
        private readonly UserService _Users;
        private readonly CredentialService _Credentials;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public IdentityRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _Users = new UserService(api.Database, api.Identity);
            _Credentials = new CredentialService(api.Database, api.Secrets);
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            const string t = "/v1.0/tenants/{tenantGuid}";

            // Sub-routes first, so they win over the record routes.
            _Api.Delete(server, t + "/users/{userGuid}/nuke", r => _Api.HandleAsync(r, c => NukeUserAsync(c, r)), o => ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "userGuid")
                .WithTag(_UserTag)
                .WithDescription("Delete the user and everything it owns: credentials, their scope grants, sessions, role assignments and maps, and its request history. Audit records are kept and one UserNuked record is added. A system administrator may nuke any user; a tenant administrator (IsTenantAdmin) only users of its own tenant and never a user with IsAdmin. Protected users and the caller itself are refused.")
                .WithResponse(200, OpenApiResponseMetadata.Json("Nuked", OpenApiSchemaMetadata.CreateRef(nameof(UserNukeResult))))
                .WithResponse(403, OpenApiResponseMetadata.Json("Not allowed for this caller or user", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema)))
                .WithResponse(404, OpenApiResponseMetadata.Json("No such user", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema)))
                .WithResponse(409, OpenApiResponseMetadata.Json("Protected user", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema))));
            _Api.Put(server, t + "/users/{userGuid}/smb-password", r => _Api.HandleAsync(r, c => SetSmbPasswordAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "userGuid"), _UserTag, "Set or replace the user's SMB password (FP10.2a), 12 to 256 characters and different from the login password. The user signs in over SMB with its ID as the user name, when the tenant accepts SMB passwords. It is stored as an encrypted NT hash and never returned; smbPasswordSetUtc says when it was set. SMB sessions signed in with an earlier one end.", nameof(SmbPasswordRequest), nameof(User), 200));
            _Api.Delete(server, t + "/users/{userGuid}/smb-password", r => _Api.HandleAsync(r, c => RemoveSmbPasswordAsync(c, r)), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "userGuid"), _UserTag, "Remove the user's SMB password. SMB sessions signed in with it end. Also answers 204 when the user has none."));
            _Api.Delete(server, t + "/users/{userGuid}/sessions", r => _Api.HandleAsync(r, c => RevokeUserSessionsAsync(c, r)), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "userGuid"), _SessionTag, "Revoke every session of the user and of its credentials."));
            _Api.Get(server, t + "/users/{userGuid}/permissions", r => _Api.HandleAsync(r, c => EffectiveAsync(c, r, PrincipalTypeEnum.User, "userGuid")), o => ManagementOpenApi.Read(ManagementOpenApi.Tenant(o), _UserTag, "The user's effective permissions (the same summary as whoami). Admin on Admin, or the user itself.", "userGuid", nameof(EffectivePermissionsResponse)));
            _Api.Get(server, t + "/credentials/{credentialGuid}/permissions", r => _Api.HandleAsync(r, c => EffectiveAsync(c, r, PrincipalTypeEnum.Credential, "credentialGuid")), o => ManagementOpenApi.Read(ManagementOpenApi.Tenant(o), _CredentialTag, "The credential's effective permissions. Admin on Admin, or the credential itself.", "credentialGuid", nameof(EffectivePermissionsResponse)));
            _Api.Post(server, t + "/credentials/{credentialGuid}/rotate", r => _Api.HandleAsync(r, c => RotateAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "credentialGuid"), _CredentialTag, "Replace the secret key (shown once in the answer) and revoke the credential's sessions. The access key is kept.", null, nameof(CredentialSecret), 200));

            _Api.Collection(server, t + "/users", "userGuid", _UserTag, nameof(User), nameof(UserRequest),
                async (c, r, q) => await _Users.EnumerateAsync(ManagementApi.Tenant(r), q, r.CancellationToken).ConfigureAwait(false),
                CreateUserAsync,
                async (c, r, id) => await _Users.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false),
                UpdateUserAsync,
                DeleteUserAsync);

            _Api.Collection(server, t + "/credentials", "credentialGuid", _CredentialTag, nameof(Credential), nameof(CredentialRequest),
                async (c, r, q) => await ListCredentialsAsync(r, q).ConfigureAwait(false),
                CreateCredentialAsync,
                async (c, r, id) => await _Credentials.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false),
                UpdateCredentialAsync,
                DeleteCredentialAsync,
                createResponseSchema: nameof(CredentialSecret),
                listFilters: new Dictionary<string, string> { { "userId", "Only credentials owned by this user" } });

            _Api.Get(server, t + "/sessions", r => _Api.HandleAsync(r, c => ListSessionsAsync(r, QueryParameters.Enumeration(r))), o => ManagementOpenApi.List(ManagementOpenApi.Tenant(o), _SessionTag, "The tenant's sessions (token IDs are never returned).", nameof(AuthSession)));
            _Api.Post(server, t + "/sessions/enumerate", r => _Api.HandleAsync(r, c => ListSessionsAsync(r, ManagementApi.ReadBody<EnumerationQuery>(r))), o => ManagementOpenApi.Enumerate(ManagementOpenApi.Tenant(o), _SessionTag, "Same as the GET list with the EnumerationQuery in the body.", nameof(AuthSession)));
            _Api.Delete(server, t + "/sessions/{sessionGuid}", r => _Api.HandleAsync(r, c => RevokeSessionAsync(c, r)), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "sessionGuid"), _SessionTag, "Revoke one session."));
        }

        private async Task<object> CreateUserAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRequest body = ManagementApi.ReadBody<UserRequest>(request);
            string? refusal = AdminFlagPolicy.CheckFlags(context, tenantId, null, body.IsAdmin, body.IsTenantAdmin);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            User user = new User();
            user.FirstName = (body.FirstName ?? String.Empty).Trim();
            user.LastName = (body.LastName ?? String.Empty).Trim();
            user.Email = body.Email ?? String.Empty;
            user.IsAdmin = body.IsAdmin ?? false;
            user.IsTenantAdmin = body.IsTenantAdmin ?? false;
            user.Active = body.Active ?? true;
            if (_Api.PosixIds != null) await _Api.PosixIds.CheckAsync(tenantId, null, body.PosixUid, body.PosixGid, request.CancellationToken).ConfigureAwait(false);
            User created = await _Users.CreateAsync(tenantId, user, body.Password ?? String.Empty, request.CancellationToken).ConfigureAwait(false);
            created = await PosixUserAsync(tenantId, created, body, true, request).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.UserCreated, context, tenantId, ResourceTypeEnum.User, created.Id, "user " + created.Email + " created" + Flags(created), 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateUserAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRequest body = ManagementApi.ReadBody<UserRequest>(request);
            User existing = await _Users.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            string? refusal = AdminFlagPolicy.CheckChange(context, existing) ?? AdminFlagPolicy.CheckFlags(context, tenantId, existing, body.IsAdmin, body.IsTenantAdmin);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            if (existing.IsProtected && body.Active == false) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected user cannot be disabled.");
            bool wasActive = existing.Active;
            if (_Api.PosixIds != null) await _Api.PosixIds.CheckAsync(tenantId, id, body.PosixUid, body.PosixGid, request.CancellationToken).ConfigureAwait(false);
            if (body.FirstName != null) existing.FirstName = body.FirstName;
            if (body.LastName != null) existing.LastName = body.LastName;
            if (body.Email != null) existing.Email = body.Email;
            if (body.IsAdmin != null) existing.IsAdmin = body.IsAdmin.Value;
            if (body.IsTenantAdmin != null) existing.IsTenantAdmin = body.IsTenantAdmin.Value;
            if (body.Active != null) existing.Active = body.Active.Value;
            User updated = await _Users.UpdateAsync(tenantId, existing, request.CancellationToken).ConfigureAwait(false);
            if (body.PosixUid != null || body.PosixGid != null)
            {
                updated = await PosixUserAsync(tenantId, updated, body, false, request).ConfigureAwait(false);
                await _Api.AuditAsync(AuditEventTypeEnum.PosixIdsChanged, context, tenantId, ResourceTypeEnum.User, id, "user " + updated.Email + " POSIX ids set to uid " + updated.PosixUid + " gid " + updated.PosixGid, 200, request.CancellationToken).ConfigureAwait(false);
            }
            if (!String.IsNullOrEmpty(body.Password))
            {
                await _Users.SetPasswordAsync(tenantId, id, body.Password, request.CancellationToken).ConfigureAwait(false);
                await _Api.AuditAsync(AuditEventTypeEnum.PasswordChanged, context, tenantId, ResourceTypeEnum.User, id, "user password changed", 200, request.CancellationToken).ConfigureAwait(false);
            }

            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            AuditEventTypeEnum kind = wasActive && !updated.Active ? AuditEventTypeEnum.UserDisabled : AuditEventTypeEnum.UserUpdated;
            await _Api.AuditAsync(kind, context, tenantId, ResourceTypeEnum.User, id, "user " + updated.Email + " updated" + Flags(updated), 200, request.CancellationToken).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteUserAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            User existing = await _Users.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            string? refusal = AdminFlagPolicy.CheckChange(context, existing);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            if (String.Equals(context.Authentication.User?.Id, id, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "A user cannot delete itself.");
            await _Users.DeleteAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.UserDeleted, context, tenantId, ResourceTypeEnum.User, id, "user " + existing.Email + " deleted", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> SetSmbPasswordAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string id = ManagementApi.Parameter(request, "userGuid");
            SmbPasswordRequest body = ManagementApi.ReadBody<SmbPasswordRequest>(request);
            User existing = await _Users.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            string? refusal = AdminFlagPolicy.CheckChange(context, existing);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            User updated = await _Users.SetSmbPasswordAsync(tenantId, id, body.Password, _Api.Secrets, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.SmbPasswordSet, context, tenantId, ResourceTypeEnum.User, id, "SMB password of user " + updated.Email + (existing.SmbPasswordSetUtc == null ? " set" : " replaced"), 200, request.CancellationToken).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> RemoveSmbPasswordAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string id = ManagementApi.Parameter(request, "userGuid");
            User existing = await _Users.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            string? refusal = AdminFlagPolicy.CheckChange(context, existing);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            if (await _Users.RemoveSmbPasswordAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false))
            {
                await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
                await _Api.AuditAsync(AuditEventTypeEnum.SmbPasswordRemoved, context, tenantId, ResourceTypeEnum.User, id, "SMB password of user " + existing.Email + " removed", 204, request.CancellationToken).ConfigureAwait(false);
            }

            return ManagementApi.NoContent(request);
        }

        private async Task<object> NukeUserAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string userId = ManagementApi.Parameter(request, "userGuid");
            return await _Api.UserNuke.NukeAsync(context, tenantId, userId, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> RevokeUserSessionsAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string userId = ManagementApi.Parameter(request, "userGuid");
            User user = await _Users.ReadAsync(tenantId, userId, request.CancellationToken).ConfigureAwait(false);
            string? refusal = AdminFlagPolicy.CheckChange(context, user);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            int revoked = await _Api.Database.Sessions.RevokeByUserAsync(tenantId, userId, "Revoked by an administrator", request.CancellationToken).ConfigureAwait(false);
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = 1000;
            while (true)
            {
                EnumerationResult<Credential> page = await _Credentials.EnumerateByUserAsync(tenantId, userId, query, request.CancellationToken).ConfigureAwait(false);
                foreach (Credential credential in page.Objects)
                {
                    revoked += await _Api.Database.Sessions.RevokeByCredentialAsync(tenantId, credential.Id, "Revoked by an administrator", request.CancellationToken).ConfigureAwait(false);
                }

                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                query.ContinuationToken = page.ContinuationToken;
            }

            await _Api.AuditAsync(AuditEventTypeEnum.SessionRevoked, context, tenantId, ResourceTypeEnum.Session, userId, revoked + " session(s) of user " + user.Email + " revoked", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> EffectiveAsync(RequestContext context, ApiRequest request, PrincipalTypeEnum principalType, string parameter)
        {
            string tenantId = ManagementApi.Tenant(request);
            string id = ManagementApi.Parameter(request, parameter);
            EffectivePermissionsResponse response = new EffectivePermissionsResponse();
            response.TenantId = tenantId;
            response.PrincipalType = EnumText.Of(principalType);
            response.PrincipalId = id;
            if (principalType == PrincipalTypeEnum.User)
            {
                User user = await _Users.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
                if (user.IsAdmin) response.Bypass = AuthorizationEvaluator.BypassIsAdmin;
                else if (user.IsTenantAdmin) response.Bypass = AuthorizationEvaluator.BypassIsTenantAdmin;
            }
            else
            {
                await _Credentials.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            }

            EffectivePermissionSet set = await _Api.Authorization.Resolver.ResolveAsync(tenantId, principalType, id, request.CancellationToken).ConfigureAwait(false);
            response.FullAccess = response.Bypass != null || set.FullAccess;
            foreach (EffectiveGrant grant in set.Grants)
            {
                response.Permissions.Add(PermissionSummary.From(grant));
                if (grant.RoleName != null && !response.Roles.Contains(grant.RoleName)) response.Roles.Add(grant.RoleName);
            }

            return response;
        }

        private async Task<EnumerationResult<Credential>> ListCredentialsAsync(ApiRequest request, EnumerationQuery query)
        {
            string tenantId = ManagementApi.Tenant(request);
            string? userId = QueryParameters.Text(request, "userId");
            if (!String.IsNullOrEmpty(userId)) return await _Credentials.EnumerateByUserAsync(tenantId, userId, query, request.CancellationToken).ConfigureAwait(false);
            return await _Credentials.EnumerateAsync(tenantId, query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CreateCredentialAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            CredentialRequest body = ManagementApi.ReadBody<CredentialRequest>(request);
            if (String.IsNullOrEmpty(body.UserId)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "userId is required.");
            User owner = await _Users.ReadAsync(tenantId, body.UserId, request.CancellationToken).ConfigureAwait(false);
            string? refusal = AdminFlagPolicy.CheckChange(context, owner);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, refusal);
            if (_Api.PosixIds != null) await _Api.PosixIds.CheckAsync(tenantId, null, body.PosixUid, body.PosixGid, request.CancellationToken).ConfigureAwait(false);
            CredentialSecret created = await _Credentials.CreateAsync(tenantId, owner.Id, body.Name ?? String.Empty, body.AuthMode ?? AuthModeEnum.Hybrid, body.ExpiresUtc, request.CancellationToken).ConfigureAwait(false);
            if (body.Active == false)
            {
                created.Credential.Active = false;
                created = new CredentialSecret(await _Credentials.UpdateAsync(tenantId, created.Credential, request.CancellationToken).ConfigureAwait(false), created.SecretKey);
            }

            created = new CredentialSecret(await PosixCredentialAsync(tenantId, created.Credential, body, true, request).ConfigureAwait(false), created.SecretKey);

            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.CredentialCreated, context, tenantId, ResourceTypeEnum.Credential, created.Credential.Id, "credential " + created.Credential.Name + " created for user " + owner.Email, 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateCredentialAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            CredentialRequest body = ManagementApi.ReadBody<CredentialRequest>(request);
            Credential existing = await _Credentials.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await CheckOwnerAsync(context, tenantId, existing, request).ConfigureAwait(false);
            bool wasActive = existing.Active;
            if (_Api.PosixIds != null) await _Api.PosixIds.CheckAsync(tenantId, id, body.PosixUid, body.PosixGid, request.CancellationToken).ConfigureAwait(false);
            if (body.Name != null) existing.Name = body.Name;
            if (body.AuthMode != null) existing.AuthMode = body.AuthMode.Value;
            if (body.ExpiresUtc != null) existing.ExpiresUtc = body.ExpiresUtc;
            if (body.Active != null) existing.Active = body.Active.Value;
            Credential updated = await _Credentials.UpdateAsync(tenantId, existing, request.CancellationToken).ConfigureAwait(false);
            if (body.PosixUid != null || body.PosixGid != null)
            {
                updated = await PosixCredentialAsync(tenantId, updated, body, false, request).ConfigureAwait(false);
                await _Api.AuditAsync(AuditEventTypeEnum.PosixIdsChanged, context, tenantId, ResourceTypeEnum.Credential, id, "credential " + updated.Name + " POSIX ids set to uid " + updated.PosixUid + " gid " + updated.PosixGid, 200, request.CancellationToken).ConfigureAwait(false);
            }
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            if (wasActive != updated.Active)
            {
                AuditEventTypeEnum kind = updated.Active ? AuditEventTypeEnum.CredentialEnabled : AuditEventTypeEnum.CredentialDisabled;
                await _Api.AuditAsync(kind, context, tenantId, ResourceTypeEnum.Credential, id, "credential " + updated.Name + (updated.Active ? " enabled" : " disabled"), 200, request.CancellationToken).ConfigureAwait(false);
            }
            return updated;
        }

        private async Task<object> DeleteCredentialAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            Credential existing = await _Credentials.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await CheckOwnerAsync(context, tenantId, existing, request).ConfigureAwait(false);
            await _Credentials.DeleteAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.CredentialDeleted, context, tenantId, ResourceTypeEnum.Credential, id, "credential " + existing.Name + " deleted", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> RotateAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string id = ManagementApi.Parameter(request, "credentialGuid");
            Credential existing = await _Credentials.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await CheckOwnerAsync(context, tenantId, existing, request).ConfigureAwait(false);
            CredentialSecret rotated = await _Credentials.RotateAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.CredentialRotated, context, tenantId, ResourceTypeEnum.Credential, id, "credential " + existing.Name + " rotated", 200, request.CancellationToken).ConfigureAwait(false);
            return rotated;
        }

        private async Task<object> ListSessionsAsync(ApiRequest request, EnumerationQuery query)
        {
            return await _Api.Database.Sessions.EnumerateAsync(ManagementApi.Tenant(request), query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> RevokeSessionAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string id = ManagementApi.Parameter(request, "sessionGuid");
            AuthSession? session = await _Api.Database.Sessions.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            if (session == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Session not found.");
            await _Api.Database.Sessions.RevokeAsync(id, "Revoked by an administrator", request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.SessionRevoked, context, tenantId, ResourceTypeEnum.Session, id, "session revoked", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task CheckOwnerAsync(RequestContext context, string tenantId, Credential credential, ApiRequest request)
        {
            User? owner = await _Api.Database.Users.ReadAsync(tenantId, credential.UserId, request.CancellationToken).ConfigureAwait(false);
            if (owner == null) return;
            string? refusal = AdminFlagPolicy.CheckChange(context, owner);
            if (refusal != null) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "Only a system administrator may change a system administrator's credentials.");
        }

        private async Task<User> PosixUserAsync(string tenantId, User user, UserRequest body, bool created, ApiRequest request)
        {
            if (_Api.PosixIds == null) return user;
            if (body.PosixUid != null || body.PosixGid != null) await _Api.PosixIds.SetUserAsync(tenantId, user.Id, body.PosixUid, body.PosixGid, request.CancellationToken).ConfigureAwait(false);
            else if (created) await _Api.PosixIds.EnsureUserAsync(tenantId, user.Id, request.CancellationToken).ConfigureAwait(false);
            else return user;
            return await _Users.ReadAsync(tenantId, user.Id, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<Credential> PosixCredentialAsync(string tenantId, Credential credential, CredentialRequest body, bool created, ApiRequest request)
        {
            if (_Api.PosixIds == null) return credential;
            if (body.PosixUid != null || body.PosixGid != null) await _Api.PosixIds.SetCredentialAsync(tenantId, credential.Id, body.PosixUid, body.PosixGid, request.CancellationToken).ConfigureAwait(false);
            else if (created) await _Api.PosixIds.EnsureCredentialAsync(tenantId, credential.Id, request.CancellationToken).ConfigureAwait(false);
            else return credential;
            return await _Credentials.ReadAsync(tenantId, credential.Id, request.CancellationToken).ConfigureAwait(false);
        }

        private static string Flags(User user)
        {
            return " (isAdmin " + (user.IsAdmin ? "true" : "false") + ", isTenantAdmin " + (user.IsTenantAdmin ? "true" : "false") + ")";
        }
    }
}
