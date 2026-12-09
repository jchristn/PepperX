namespace PepperX.Warden.Core.Database
{
    using System;
    using PepperX.Warden.Core.Requests;

    /// <summary>
    /// Turns a <see cref="RequestHistoryFilter"/> into a predicate over <c>requesthistory</c>. The predicate is plain
    /// SQL that every provider accepts; each provider's <c>Queries/</c> class supplies the statements around it.
    /// Thread-safe.
    /// </summary>
    public static class RequestHistoryFilterSql
    {
        /// <summary>
        /// Build the predicate for a tenant-scoped call: the tenant argument always applies, and
        /// <see cref="RequestHistoryFilter.TenantId"/> is ignored.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter, or null.</param>
        /// <returns>The predicate. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        public static SqlPredicate ForTenant(string tenantId, RequestHistoryFilter? filter)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            SqlPredicate predicate = new SqlPredicate();
            predicate.Add("tenantguid = @tenantguid").With("tenantguid", tenantId);
            AddFilter(predicate, filter);
            return predicate;
        }

        /// <summary>
        /// Build the predicate for a system call: <see cref="RequestHistoryFilter.TenantId"/> applies when set.
        /// </summary>
        /// <param name="filter">Filter, or null.</param>
        /// <returns>The predicate. Never null.</returns>
        public static SqlPredicate ForSystem(RequestHistoryFilter? filter)
        {
            SqlPredicate predicate = new SqlPredicate();
            if (filter != null && !String.IsNullOrEmpty(filter.TenantId)) predicate.Add("tenantguid = @tenantguid").With("tenantguid", filter.TenantId);
            AddFilter(predicate, filter);
            return predicate;
        }

        private static void AddFilter(SqlPredicate predicate, RequestHistoryFilter? filter)
        {
            if (filter == null) return;
            if (!String.IsNullOrEmpty(filter.UserId)) predicate.Equal("userguid", "f_user", filter.UserId);
            if (!String.IsNullOrEmpty(filter.Method)) predicate.Equal("method", "f_method", filter.Method.Trim().ToUpperInvariant());
            predicate.Equal("statuscode", "f_status", filter.StatusCode);
            predicate.Equal("protocol", "f_protocol", filter.Protocol?.ToString());
            if (!String.IsNullOrEmpty(filter.PathContains))
            {
                predicate.Add("LOWER(path) LIKE @f_path ESCAPE '!'").With("f_path", "%" + EnumerationExecutor.EscapeLike(filter.PathContains.ToLowerInvariant()) + "%");
            }

            if (filter.FromUtc != null) predicate.Add("createdutc >= @f_from").With("f_from", filter.FromUtc.Value);
            if (filter.ToUtc != null) predicate.Add("createdutc < @f_to").With("f_to", filter.ToUtc.Value);
        }
    }
}
