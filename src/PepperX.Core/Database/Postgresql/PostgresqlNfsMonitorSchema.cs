namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 48 (archive/FILE_PROTOCOLS_PLAN.md L12): the NFSv3 clients to tell when the server that holds their locks loses them, and
    /// what they are still to be told. Additive; moves no data. Migration 47 belongs to another change.
    /// </summary>
    internal static class PostgresqlNfsMonitorSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 48;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements. Every one is idempotent.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // A client is told apart by all four; the address of the server is empty when it is not known.
                @"CREATE TABLE IF NOT EXISTS fs_monitored_clients (
                    instance_id varchar(256) NOT NULL,
                    client_name text NOT NULL,
                    client_address varchar(64) NOT NULL,
                    server_address varchar(64) NOT NULL DEFAULT '',
                    client_state integer NOT NULL,
                    recorded_utc timestamptz NOT NULL,
                    PRIMARY KEY (instance_id, client_name, client_address, server_address)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_monitored_clients_name ON fs_monitored_clients (client_name);",

                // The sender keeps its claim while it sends; another one takes over when the claim ends.
                @"CREATE TABLE IF NOT EXISTS fs_client_notifications (
                    instance_id varchar(256) NOT NULL,
                    client_name text NOT NULL,
                    client_address varchar(64) NOT NULL,
                    server_address varchar(64) NOT NULL DEFAULT '',
                    client_state integer NOT NULL,
                    recorded_utc timestamptz NOT NULL,
                    state integer NOT NULL,
                    captured_utc timestamptz NOT NULL,
                    claimed_by varchar(300) NULL,
                    claimed_until timestamptz NULL,
                    PRIMARY KEY (instance_id, client_name, client_address, server_address)
                );",

                // NSM state numbers: odd while a server runs, and never used twice.
                @"CREATE SEQUENCE IF NOT EXISTS fs_status_monitor_state_seq AS integer INCREMENT BY 2 START WITH 1 CYCLE;"
            };
        }

        #endregion
    }
}
