namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// Which current (<c>Active</c>) rows of a key a versioning retire touches (<see cref="PostgresqlVersioning"/>).
    /// </summary>
    internal enum RetireScopeEnum
    {
        /// <summary>
        /// Every current row, live or expired (a write or an explicit delete).
        /// </summary>
        All,

        /// <summary>
        /// Only a live current row; an expired one is left for the sweeper (a client delete).
        /// </summary>
        LiveOnly,

        /// <summary>
        /// Only an expired current row (TTL expiry, D2).
        /// </summary>
        ExpiredOnly
    }
}
