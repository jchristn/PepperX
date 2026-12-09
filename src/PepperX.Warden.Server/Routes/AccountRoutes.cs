namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Accounts and administrators (W15.2), system administrators only: <c>/v1.0/accounts</c> and <c>/v1.0/admins</c>.
    /// Password hashes never leave the server; a password in an administrator body is hashed and the administrator's
    /// sessions are revoked when it changes. Thread-safe.
    /// </summary>
    public sealed class AccountRoutes
    {
        private const string _AccountTag = "Accounts";
        private const string _AdminTag = "Administrators";
        private readonly ManagementApi _Api;
        private readonly AccountService _Accounts;
        private readonly AdministratorService _Admins;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public AccountRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _Accounts = new AccountService(api.Database);
            _Admins = new AdministratorService(api.Database, api.Identity);
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            _Api.Collection(server, "/v1.0/accounts", "accountGuid", _AccountTag, nameof(Account), nameof(AccountRequest),
                async (c, r, q) => await _Accounts.EnumerateAsync(q, r.CancellationToken).ConfigureAwait(false),
                CreateAccountAsync,
                async (c, r, id) => await _Accounts.ReadAsync(id, r.CancellationToken).ConfigureAwait(false),
                UpdateAccountAsync,
                DeleteAccountAsync);

            _Api.Collection(server, "/v1.0/admins", "adminGuid", _AdminTag, nameof(Administrator), nameof(AdministratorRequest),
                async (c, r, q) => await _Admins.EnumerateAsync(q, r.CancellationToken).ConfigureAwait(false),
                CreateAdminAsync,
                async (c, r, id) => await _Admins.ReadAsync(id, r.CancellationToken).ConfigureAwait(false),
                UpdateAdminAsync,
                DeleteAdminAsync);
        }

        private async Task<object> CreateAccountAsync(RequestContext context, ApiRequest request)
        {
            AccountRequest body = ManagementApi.ReadBody<AccountRequest>(request);
            Account created = await _Accounts.CreateAsync(IdentityRules.RequireName(body.Name, "account"), false, request.CancellationToken).ConfigureAwait(false);
            if (body.Active == false) created = await _Accounts.UpdateAsync(created.Id, created.Name, false, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(null, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AccountCreated, context, null, ResourceTypeEnum.Account, created.Id, "account " + created.Name + " created", 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateAccountAsync(RequestContext context, ApiRequest request, string id)
        {
            AccountRequest body = ManagementApi.ReadBody<AccountRequest>(request);
            Account existing = await _Accounts.ReadAsync(id, request.CancellationToken).ConfigureAwait(false);
            Account updated = await _Accounts.UpdateAsync(id, body.Name ?? existing.Name, body.Active ?? existing.Active, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(null, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AccountUpdated, context, null, ResourceTypeEnum.Account, id, "account " + updated.Name + " updated", 200, request.CancellationToken).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteAccountAsync(RequestContext context, ApiRequest request, string id)
        {
            await _Accounts.DeleteAsync(id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(null, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AccountDeleted, context, null, ResourceTypeEnum.Account, id, "account deleted", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> CreateAdminAsync(RequestContext context, ApiRequest request)
        {
            AdministratorRequest body = ManagementApi.ReadBody<AdministratorRequest>(request);
            Administrator admin = new Administrator();
            admin.AccountId = String.IsNullOrEmpty(body.AccountId) ? null : body.AccountId;
            admin.FirstName = (body.FirstName ?? String.Empty).Trim();
            admin.LastName = (body.LastName ?? String.Empty).Trim();
            admin.Email = body.Email ?? String.Empty;
            admin.Telephone = body.Telephone;
            admin.Active = body.Active ?? true;
            Administrator created = await _Admins.CreateAsync(admin, body.Password ?? String.Empty, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(null, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AdministratorCreated, context, null, ResourceTypeEnum.Admin, created.Id, "administrator " + created.Email + " created", 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateAdminAsync(RequestContext context, ApiRequest request, string id)
        {
            AdministratorRequest body = ManagementApi.ReadBody<AdministratorRequest>(request);
            Administrator existing = await _Admins.ReadAsync(id, request.CancellationToken).ConfigureAwait(false);
            if (body.FirstName != null) existing.FirstName = body.FirstName;
            if (body.LastName != null) existing.LastName = body.LastName;
            if (body.Email != null) existing.Email = body.Email;
            if (body.Telephone != null) existing.Telephone = body.Telephone.Length == 0 ? null : body.Telephone;
            if (body.Active != null) existing.Active = body.Active.Value;
            if (existing.IsProtected && body.Active == false) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected administrator cannot be disabled.");
            Administrator updated = await _Admins.UpdateAsync(existing, request.CancellationToken).ConfigureAwait(false);
            if (!String.IsNullOrEmpty(body.Password))
            {
                await _Admins.SetPasswordAsync(id, body.Password, request.CancellationToken).ConfigureAwait(false);
                await _Api.AuditAsync(AuditEventTypeEnum.PasswordChanged, context, null, ResourceTypeEnum.Admin, id, "administrator password changed", 200, request.CancellationToken).ConfigureAwait(false);
            }

            await _Api.NotifyAsync(null, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AdministratorUpdated, context, null, ResourceTypeEnum.Admin, id, "administrator " + updated.Email + " updated", 200, request.CancellationToken).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteAdminAsync(RequestContext context, ApiRequest request, string id)
        {
            if (String.Equals(context.Authentication.Administrator?.Id, id, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "An administrator cannot delete itself.");
            await _Admins.DeleteAsync(id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(null, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.AdministratorDeleted, context, null, ResourceTypeEnum.Admin, id, "administrator deleted", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }
    }
}
