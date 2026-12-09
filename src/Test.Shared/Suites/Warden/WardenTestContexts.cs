namespace Test.Shared.Suites.Warden
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Authenticated <see cref="RequestContext"/> values for tests that need a principal before W4's authentication
    /// exists.
    /// </summary>
    public static class WardenTestContexts
    {
        /// <summary>
        /// A user authenticated with a bearer token in its own tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User ID.</param>
        /// <param name="tenantAdmin">Whether the user has IsTenantAdmin.</param>
        /// <returns>The context.</returns>
        public static RequestContext User(string tenantId, string userId, bool tenantAdmin = false)
        {
            User user = new User();
            user.Id = userId;
            user.TenantId = tenantId;
            user.Email = userId + "@example.com";
            user.IsTenantAdmin = tenantAdmin;
            RequestContext context = new RequestContext();
            context.CorrelationId = "corr-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            context.TraceId = Guid.NewGuid().ToString("N");
            context.Protocol = ProtocolEnum.Management;
            context.Method = "GET";
            context.SourceIp = "127.0.0.1";
            context.TenantId = tenantId;
            context.Authentication.Result = AuthenticationResultEnum.Success;
            context.Authentication.Scheme = AuthSchemeEnum.BearerToken;
            context.Authentication.PrincipalType = PrincipalTypeEnum.User;
            context.Authentication.PrincipalId = userId;
            context.Authentication.SessionId = "ses_" + userId;
            context.Authentication.User = user;
            return context;
        }

        /// <summary>
        /// A system administrator with no tenant.
        /// </summary>
        /// <returns>The context.</returns>
        public static RequestContext Administrator()
        {
            Administrator admin = new Administrator();
            admin.Email = "admin@example.com";
            RequestContext context = new RequestContext();
            context.CorrelationId = "corr-admin";
            context.Protocol = ProtocolEnum.Management;
            context.Method = "GET";
            context.Authentication.Result = AuthenticationResultEnum.Success;
            context.Authentication.Scheme = AuthSchemeEnum.AdminApiKey;
            context.Authentication.PrincipalType = PrincipalTypeEnum.Administrator;
            context.Authentication.PrincipalId = admin.Id;
            context.Authentication.Administrator = admin;
            return context;
        }
    }
}
