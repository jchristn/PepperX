namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IKeyRenameMethods"/>, over the <c>key_renames</c> table the 0.7.0 migration fills.
    /// </summary>
    internal sealed class PostgresqlKeyRenameMethods : IKeyRenameMethods
    {
        #region Private-Members

        private const string _Columns = "r.id, r.container_id, COALESCE(c.name, '') AS cname, r.object_id, r.old_key, r.new_key, r.rule, r.renamed_utc";
        private const string _From = " FROM key_renames r LEFT JOIN containers c ON c.id = r.container_id";
        private const char _TokenSeparator = '|';

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        internal PostgresqlKeyRenameMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<EnumerationResult<KeyRename>> EnumerateAsync(KeyRenameQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            List<string> conditions = new List<string> { "true" };
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            if (!String.IsNullOrEmpty(query.Container))
            {
                conditions.Add("c.name = @cname");
                parameters.Add(new NpgsqlParameter("cname", query.Container));
            }
            if (query.Rule.HasValue)
            {
                conditions.Add("r.rule = @rule");
                parameters.Add(new NpgsqlParameter("rule", query.Rule.Value.ToString()));
            }
            if (query.CreatedAfterUtc.HasValue)
            {
                conditions.Add("r.renamed_utc > @after");
                parameters.Add(new NpgsqlParameter("after", Converters.AsUtc(query.CreatedAfterUtc.Value)));
            }
            if (query.CreatedBeforeUtc.HasValue)
            {
                conditions.Add("r.renamed_utc < @before");
                parameters.Add(new NpgsqlParameter("before", Converters.AsUtc(query.CreatedBeforeUtc.Value)));
            }
            string where = String.Join(" AND ", conditions);
            string window = where;
            bool hasToken = !String.IsNullOrEmpty(query.ContinuationToken);
            if (hasToken)
            {
                string[] parts;
                try
                {
                    parts = Encoding.UTF8.GetString(Convert.FromBase64String(query.ContinuationToken!)).Split(_TokenSeparator);
                }
                catch (FormatException)
                {
                    throw new ArgumentException("ContinuationToken is not one that this list returned.");
                }
                if (parts.Length != 3) throw new ArgumentException("ContinuationToken is not one that this list returned.");
                window += " AND (COALESCE(c.name, ''), r.old_key, r.id) > (@aname, @akey, @aid)";
                parameters.Add(new NpgsqlParameter("aname", parts[0]));
                parameters.Add(new NpgsqlParameter("akey", NpgsqlDbType.Bytea) { Value = Convert.FromHexString(parts[1]) });
                parameters.Add(new NpgsqlParameter("aid", parts[2]));
            }

            EnumerationResult<KeyRename> result = new EnumerationResult<KeyRename> { MaxResults = query.MaxResults };
            List<KeyRename> page = new List<KeyRename>();
            List<byte[]> oldKeys = new List<byte[]>();
            int skip = hasToken ? 0 : query.Skip;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT (SELECT count(*)" + _From + " WHERE " + where + "), (SELECT count(*)" + _From + " WHERE " + window + "); " +
                "SELECT " + _Columns + _From + " WHERE " + window + " ORDER BY COALESCE(c.name, ''), r.old_key, r.id LIMIT @limit OFFSET @skip;"))
            {
                cmd.Parameters.AddRange(parameters.ToArray());
                cmd.Parameters.AddWithValue("limit", query.MaxResults);
                cmd.Parameters.AddWithValue("skip", skip);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    result.TotalRecords = reader.GetInt64(0);
                    long available = reader.GetInt64(1) - skip;
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        byte[] old = reader.GetFieldValue<byte[]>(4);
                        oldKeys.Add(old);
                        page.Add(Read(reader, old));
                    }
                    result.RecordsRemaining = Math.Max(0, available - page.Count);
                }
            }
            result.Objects = page;
            result.EndOfResults = result.RecordsRemaining == 0 || page.Count == 0;
            if (!result.EndOfResults)
            {
                KeyRename last = page[page.Count - 1];
                string raw = last.ContainerName + _TokenSeparator + Convert.ToHexString(oldKeys[oldKeys.Count - 1]) + _TokenSeparator + last.Id;
                result.ContinuationToken = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
            }
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        #endregion

        #region Private-Methods

        private static KeyRename Read(NpgsqlDataReader reader, byte[] old)
        {
            KeyRename rename = new KeyRename
            {
                Id = reader.GetString(0),
                ContainerId = reader.GetString(1),
                ContainerName = reader.GetString(2),
                ObjectId = reader.IsDBNull(3) ? null : reader.GetInt64(3),
                NewKey = RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(5)),
                RenamedUtc = DateTime.SpecifyKind(reader.GetDateTime(7), DateTimeKind.Utc)
            };
            if (Enum.TryParse(reader.GetString(6), false, out KeyRenameRuleEnum rule)) rename.Rule = rule;
            if (IsText(old)) rename.OldKey = Encoding.UTF8.GetString(old);
            else rename.OldKeyBase64 = Convert.ToBase64String(old);
            return rename;
        }

        private static bool IsText(byte[] bytes)
        {
            if (Array.IndexOf(bytes, (byte)0) >= 0) return false;
            try
            {
                new UTF8Encoding(false, true).GetString(bytes);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        #endregion
    }
}
