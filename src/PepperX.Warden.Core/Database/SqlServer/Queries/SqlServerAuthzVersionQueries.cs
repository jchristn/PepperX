namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// SQL Server SQL for <c>authzversion</c>, the monotonic authorization counters (W5.8).
    /// </summary>
    public static class SqlServerAuthzVersionQueries
    {
        /// <summary>
        /// Read one counter.
        /// </summary>
        public const string Select = "SELECT version FROM authzversion WHERE scope = @scope";

        /// <summary>
        /// Increment one counter, creating it at 1.
        /// </summary>
        public const string Increment = "MERGE authzversion WITH (HOLDLOCK) AS t USING (SELECT @scope AS scope) AS s ON t.scope = s.scope WHEN MATCHED THEN UPDATE SET version = t.version + 1, lastupdateutc = @now WHEN NOT MATCHED THEN INSERT (scope, version, createdutc, lastupdateutc) VALUES (@scope, 1, @now, @now);";

        /// <summary>
        /// Build the increment statement for a scope.
        /// </summary>
        /// <param name="scope">A tenant ID, or <c>_global</c>.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement IncrementStatement(string scope)
        {
            return new SqlStatement(Increment).With("scope", scope).With("now", DateTime.UtcNow);
        }

        /// <summary>
        /// Most scopes read by one <see cref="SelectManyStatement"/>, well under every provider's parameter limit.
        /// </summary>
        public const int SelectManyBatch = 500;

        /// <summary>
        /// Build a statement that reads several counters (<c>scope</c>, <c>version</c>).
        /// </summary>
        /// <param name="scopes">Scopes; at most <see cref="SelectManyBatch"/>, at least one.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement SelectManyStatement(IReadOnlyList<string> scopes)
        {
            StringBuilder sb = new StringBuilder("SELECT scope, version FROM authzversion WHERE scope IN (");
            for (int i = 0; i < scopes.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append("@s").Append(i);
            }

            sb.Append(')');
            SqlStatement statement = new SqlStatement(sb.ToString());
            for (int i = 0; i < scopes.Count; i++) statement.With("s" + i, scopes[i]);
            return statement;
        }
    }
}
