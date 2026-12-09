namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>mcpsessions</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerMcpSessionQueries
    {
        /// <summary>
        /// Insert; the unique index on the session ID refuses a second binding.
        /// </summary>
        public const string Insert = "INSERT INTO mcpsessions (guid, mcpsessionid, tenantguid, principaltype, principalguid, sessionguid, expiresutc, active, createdutc, lastupdateutc) VALUES (@guid, @mcpsessionid, @tenantguid, @principaltype, @principalguid, @sessionguid, @expiresutc, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Select by session ID.
        /// </summary>
        public const string Select = "SELECT guid, mcpsessionid, tenantguid, principaltype, principalguid, sessionguid, expiresutc, createdutc, lastupdateutc FROM mcpsessions WHERE mcpsessionid = @mcpsessionid";

        /// <summary>
        /// Move the expiry.
        /// </summary>
        public const string Renew = "UPDATE mcpsessions SET expiresutc = @expiresutc, lastupdateutc = @lastupdateutc WHERE mcpsessionid = @mcpsessionid";

        /// <summary>
        /// Delete by session ID.
        /// </summary>
        public const string Delete = "DELETE FROM mcpsessions WHERE mcpsessionid = @mcpsessionid";

        /// <summary>
        /// Delete expired bindings.
        /// </summary>
        public const string Prune = "DELETE FROM mcpsessions WHERE expiresutc < @before";
    }
}
