namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Database providers Warden can store its records in (<c>BACKEND_ARCHITECTURE.md</c>, Database).
    /// </summary>
    public enum DatabaseTypeEnum
    {
        /// <summary>
        /// SQLite, the default, in a single file.
        /// </summary>
        Sqlite,

        /// <summary>
        /// MySQL 8.4 or later.
        /// </summary>
        Mysql,

        /// <summary>
        /// PostgreSQL 16 or later.
        /// </summary>
        Postgresql,

        /// <summary>
        /// SQL Server 2022 or later.
        /// </summary>
        SqlServer
    }
}
