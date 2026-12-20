namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Reads one page of a table whose identifiers sort by creation time.
    /// </summary>
    internal static class PostgresqlPage
    {
        internal static async Task<EnumerationResult<T>> ReadAsync<T>(NpgsqlDataSource source, string table, string columns, List<string> conditions, List<NpgsqlParameter> parameters, EnumerationQuery query,
            Func<NpgsqlDataReader, T> read, Func<T, string> idOf, string idPrefix, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (query.CreatedAfterUtc.HasValue)
            {
                conditions.Add("created_utc > @createdAfter");
                parameters.Add(new NpgsqlParameter("createdAfter", Converters.AsUtc(query.CreatedAfterUtc.Value)));
            }
            if (query.CreatedBeforeUtc.HasValue)
            {
                conditions.Add("created_utc < @createdBefore");
                parameters.Add(new NpgsqlParameter("createdBefore", Converters.AsUtc(query.CreatedBeforeUtc.Value)));
            }
            string where = " WHERE " + (conditions.Count == 0 ? "true" : String.Join(" AND ", conditions));
            bool isAscending = query.Ordering == EnumerationOrderEnum.CreatedAscending;
            bool hasToken = !String.IsNullOrEmpty(query.ContinuationToken);
            if (hasToken && !query.ContinuationToken!.StartsWith(idPrefix, StringComparison.Ordinal)) throw new ArgumentException("ContinuationToken is not one that this list returned.");
            string window = hasToken ? where + " AND id " + (isAscending ? ">" : "<") + " @after" : where;

            EnumerationResult<T> result = new EnumerationResult<T> { MaxResults = query.MaxResults };
            List<T> page = new List<T>();
            long available;
            await using (NpgsqlCommand cmd = source.CreateCommand(
                "SELECT (SELECT count(*) FROM " + table + where + "), (SELECT count(*) FROM " + table + window + "); " +
                "SELECT " + columns + " FROM " + table + window + " ORDER BY id " + (isAscending ? "ASC" : "DESC") + " LIMIT @limit OFFSET @skip;"))
            {
                cmd.Parameters.AddRange(parameters.ToArray());
                if (hasToken) cmd.Parameters.AddWithValue("after", query.ContinuationToken!);
                int skip = hasToken ? 0 : query.Skip;
                cmd.Parameters.AddWithValue("limit", query.MaxResults);
                cmd.Parameters.AddWithValue("skip", skip);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    result.TotalRecords = reader.GetInt64(0);
                    available = reader.GetInt64(1) - skip;
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(read(reader));
                }
            }
            result.Objects = page;
            result.RecordsRemaining = Math.Max(0, available - page.Count);
            result.EndOfResults = result.RecordsRemaining == 0 || page.Count == 0;
            if (!result.EndOfResults) result.ContinuationToken = idOf(page[page.Count - 1]);
            result.EndUtc = DateTime.UtcNow;
            return result;
        }
    }
}
