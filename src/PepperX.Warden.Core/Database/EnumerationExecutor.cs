namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Runs an <see cref="EnumerationPlan"/> (<c>BACKEND_ARCHITECTURE.md</c>, Retrieval and Enumeration): filters,
    /// ordering, and paging happen in SQL; the continuation token is the ID of the last record on the previous page,
    /// resolved to its sort key inside the same scope; ties break on the primary key. Thread-safe.
    /// </summary>
    public static class EnumerationExecutor
    {
        /// <summary>
        /// Run one page.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <param name="database">Driver.</param>
        /// <param name="plan">Plan.</param>
        /// <param name="query">Query; null for the defaults.</param>
        /// <param name="map">Maps a row to a record.</param>
        /// <param name="idOf">Returns a record's ID, which becomes the continuation token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page. Never null.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="EnumerationQueryException">The continuation token is unknown in this scope, or the
        /// resource has no name ordering.</exception>
        public static async Task<EnumerationResult<T>> RunAsync<T>(
            DatabaseDriverBase database,
            EnumerationPlan plan,
            EnumerationQuery? query,
            Func<DataRow, T> map,
            Func<T, string> idOf,
            CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(database);
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(map);
            ArgumentNullException.ThrowIfNull(idOf);
            if (query == null) query = new EnumerationQuery();
            Stopwatch watch = Stopwatch.StartNew();

            bool byName = query.Ordering == EnumerationOrderEnum.NameAscending || query.Ordering == EnumerationOrderEnum.NameDescending;
            if (byName && plan.NameColumn == null) throw new EnumerationQueryException("This resource cannot be ordered by name.");
            bool ascending = query.Ordering == EnumerationOrderEnum.CreatedAscending || query.Ordering == EnumerationOrderEnum.NameAscending;
            string orderColumn = byName ? plan.NameColumn! : "createdutc";
            string direction = ascending ? "ASC" : "DESC";

            List<string> filters = new List<string>();
            Dictionary<string, object?> parameters = new Dictionary<string, object?>(plan.Parameters, StringComparer.Ordinal);
            if (!String.IsNullOrEmpty(plan.Predicate)) filters.Add("(" + plan.Predicate + ")");
            if (query.CreatedAfterUtc != null)
            {
                filters.Add("createdutc > @createdafter");
                parameters["createdafter"] = query.CreatedAfterUtc.Value;
            }

            if (query.CreatedBeforeUtc != null)
            {
                filters.Add("createdutc < @createdbefore");
                parameters["createdbefore"] = query.CreatedBeforeUtc.Value;
            }

            if (!String.IsNullOrEmpty(query.Search) && plan.SearchColumns.Length > 0)
            {
                List<string> any = new List<string>();
                foreach (string column in plan.SearchColumns) any.Add("LOWER(" + column + ") LIKE @search ESCAPE '!'");
                filters.Add("(" + String.Join(" OR ", any) + ")");
                parameters["search"] = "%" + EscapeLike(query.Search.ToLowerInvariant()) + "%";
            }

            string where = filters.Count > 0 ? " WHERE " + String.Join(" AND ", filters) : String.Empty;
            long total = await CountAsync(database, "SELECT COUNT(*) AS c FROM " + plan.Table + where, parameters, token).ConfigureAwait(false);

            string keyset = String.Empty;
            if (query.ContinuationToken != null)
            {
                SqlStatement cursor = new SqlStatement("SELECT " + orderColumn + " AS k, id AS kid FROM " + plan.Table + " WHERE guid = @cursor" + (String.IsNullOrEmpty(plan.Predicate) ? String.Empty : " AND (" + plan.Predicate + ")"));
                foreach (KeyValuePair<string, object?> p in plan.Parameters) cursor.With(p.Key, p.Value);
                cursor.With("cursor", query.ContinuationToken);
                DataTable found = await database.ExecuteAsync(cursor, false, token).ConfigureAwait(false);
                if (found.Rows.Count == 0) throw new EnumerationQueryException("The continuation token does not match a record in this collection.");
                parameters["k"] = found.Rows[0]["k"];
                parameters["kid"] = found.Rows[0]["kid"];
                string op = ascending ? ">" : "<";
                keyset = "(" + orderColumn + " " + op + " @k OR (" + orderColumn + " = @k AND id " + op + " @kid))";
            }

            string pageWhere = where;
            if (keyset.Length > 0) pageWhere = where.Length > 0 ? where + " AND " + keyset : " WHERE " + keyset;
            int skip = query.ContinuationToken == null ? query.Skip : 0;

            SqlStatement page = new SqlStatement("SELECT " + plan.Columns + " FROM " + plan.Table + pageWhere + " ORDER BY " + orderColumn + " " + direction + ", id " + direction + " " + plan.Paging);
            foreach (KeyValuePair<string, object?> p in parameters) page.With(p.Key, p.Value);
            page.With("take", query.MaxResults).With("skip", skip);
            DataTable rows = await database.ExecuteAsync(page, false, token).ConfigureAwait(false);

            List<T> objects = new List<T>(rows.Rows.Count);
            foreach (DataRow row in rows.Rows) objects.Add(map(row));

            long remaining;
            if (keyset.Length > 0)
            {
                long after = await CountAsync(database, "SELECT COUNT(*) AS c FROM " + plan.Table + pageWhere, parameters, token).ConfigureAwait(false);
                remaining = after - objects.Count;
            }
            else
            {
                remaining = total - skip - objects.Count;
            }

            string? next = objects.Count > 0 ? idOf(objects[objects.Count - 1]) : null;
            EnumerationResult<T> result = EnumerationResult<T>.Build(query, total, remaining, objects, next);
            result.TotalMs = watch.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <summary>
        /// Escape <c>%</c>, <c>_</c>, and <c>!</c> for a <c>LIKE ... ESCAPE '!'</c> pattern.
        /// </summary>
        /// <param name="value">Raw text.</param>
        /// <returns>Escaped text.</returns>
        public static string EscapeLike(string value)
        {
            StringBuilder sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                if (c == '!' || c == '%' || c == '_') sb.Append('!');
                sb.Append(c);
            }

            return sb.ToString();
        }

        private static async Task<long> CountAsync(DatabaseDriverBase database, string sql, Dictionary<string, object?> parameters, CancellationToken token)
        {
            SqlStatement statement = new SqlStatement(sql);
            foreach (KeyValuePair<string, object?> p in parameters) statement.With(p.Key, p.Value);
            DataTable table = await database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            return RowReader.GetInt64(table.Rows[0], "c");
        }
    }
}
