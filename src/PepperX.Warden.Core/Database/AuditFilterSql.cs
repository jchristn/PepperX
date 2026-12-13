namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Requests;

    /// <summary>
    /// Turns an <see cref="AuditFilter"/> into a predicate over <c>auditrecords</c>. The predicate is plain SQL that
    /// every provider accepts; each provider's <c>Queries/</c> class supplies the statements around it. Thread-safe.
    /// </summary>
    public static class AuditFilterSql
    {
        /// <summary>
        /// Build the predicate for a tenant-scoped call: the tenant argument always applies, and
        /// <see cref="AuditFilter.TenantId"/> is ignored.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter, or null.</param>
        /// <returns>The predicate. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        public static SqlPredicate ForTenant(string tenantId, AuditFilter? filter)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            SqlPredicate predicate = new SqlPredicate();
            predicate.Add("tenantguid = @tenantguid").With("tenantguid", tenantId);
            AddFilter(predicate, filter);
            return predicate;
        }

        /// <summary>
        /// Build the predicate for a system call: <see cref="AuditFilter.TenantId"/> applies when set.
        /// </summary>
        /// <param name="filter">Filter, or null.</param>
        /// <returns>The predicate. Never null.</returns>
        public static SqlPredicate ForSystem(AuditFilter? filter)
        {
            SqlPredicate predicate = new SqlPredicate();
            if (filter != null && !String.IsNullOrEmpty(filter.TenantId)) predicate.Add("tenantguid = @tenantguid").With("tenantguid", filter.TenantId);
            AddFilter(predicate, filter);
            return predicate;
        }

        private static void AddFilter(SqlPredicate predicate, AuditFilter? filter)
        {
            if (filter == null) return;
            if (filter.EventTypes.Count > 0)
            {
                List<string> names = new List<string>();
                int i = 0;
                foreach (AuditEventTypeEnum type in new HashSet<AuditEventTypeEnum>(filter.EventTypes))
                {
                    string name = "f_et" + i.ToString(CultureInfo.InvariantCulture);
                    names.Add("@" + name);
                    predicate.With(name, type.ToString());
                    i++;
                }

                predicate.Add("eventtype IN (" + String.Join(", ", names) + ")");
            }

            predicate.Equal("principalguid", "f_principal", Empty(filter.PrincipalId));
            predicate.Equal("userguid", "f_user", Empty(filter.UserId));
            predicate.Equal("credentialguid", "f_credential", Empty(filter.CredentialId));
            predicate.Equal("sessionguid", "f_session", Empty(filter.SessionId));
            predicate.Equal("resourceguid", "f_resource", Empty(filter.ResourceId));
            predicate.Equal("requestid", "f_request", Empty(filter.RequestId));
            predicate.Equal("correlationid", "f_correlation", Empty(filter.CorrelationId));
            predicate.Equal("protocol", "f_protocol", filter.Protocol?.ToString());
            predicate.Equal("requesttype", "f_requesttype", Empty(filter.RequestType));
            predicate.Equal("statuscode", "f_status", filter.StatusCode);
            predicate.Equal("authenticationresult", "f_authn", filter.AuthenticationResult?.ToString());
            predicate.Equal("authorizationresult", "f_authz", filter.AuthorizationResult?.ToString());
            if (filter.FromUtc != null) predicate.Add("createdutc >= @f_from").With("f_from", filter.FromUtc.Value);
            if (filter.ToUtc != null) predicate.Add("createdutc < @f_to").With("f_to", filter.ToUtc.Value);
        }

        private static string? Empty(string? value)
        {
            return String.IsNullOrEmpty(value) ? null : value;
        }
    }
}
