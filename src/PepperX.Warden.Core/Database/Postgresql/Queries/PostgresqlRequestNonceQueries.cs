namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// PostgreSQL SQL for <c>requestnonces</c>.
    /// </summary>
    public static class PostgresqlRequestNonceQueries
    {
        /// <summary>
        /// Insert a nonce; the unique index refuses a replay.
        /// </summary>
        public const string Insert = "INSERT INTO requestnonces (tenantguid, accesskey, nonce, expiresutc, createdutc) VALUES (@tenantguid, @accesskey, @nonce, @expiresutc, @createdutc)";

        /// <summary>
        /// Count one nonce.
        /// </summary>
        public const string Count = "SELECT COUNT(*) AS c FROM requestnonces WHERE tenantguid = @tenantguid AND accesskey = @accesskey AND nonce = @nonce";

        /// <summary>
        /// Delete expired nonces.
        /// </summary>
        public const string Prune = "DELETE FROM requestnonces WHERE expiresutc < @before";
    }
}
