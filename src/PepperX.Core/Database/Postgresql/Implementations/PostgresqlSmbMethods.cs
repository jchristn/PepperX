namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="ISmbMethods"/> over <c>smb_shares</c>, <c>smb_accounts</c>, and <c>smb_secrets</c>
    /// (migration 28).
    /// </summary>
    internal sealed class PostgresqlSmbMethods : ISmbMethods
    {
        #region Private-Members

        private const string _ShareColumns = "s.id, s.name, COALESCE(c.name, '') AS cname, s.container_id, s.path, s.folder_object_id, s.client_networks, s.read_only, " +
            "s.accounts, s.guest_access, s.encryption, s.write_through_always, s.last_client_address, s.last_client_utc, s.created_utc, s.last_update_utc";
        private const string _ShareFrom = " FROM smb_shares s LEFT JOIN containers c ON c.id = s.container_id";
        private const string _AccountColumns = "name, uid, gid, groups, nt_hash, password_set_utc, created_utc, last_update_utc";
        private const string _AccountKeyName = "account_key";
        private const string _UniqueViolation = "23505";

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        internal PostgresqlSmbMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<List<SmbShare>> ListSharesAsync(CancellationToken token = default)
        {
            List<SmbShare> ret = new List<SmbShare>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _ShareColumns + _ShareFrom + " LIMIT " + ISmbMethods.MaxRecords + ";"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) ret.Add(ReadShare(reader));
            }
            return ret;
        }

        /// <inheritdoc />
        public async Task<SmbShare?> ReadShareAsync(string id, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _ShareColumns + _ShareFrom + " WHERE s.id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return ReadShare(reader);
                }
            }
            return null;
        }

        /// <inheritdoc />
        public async Task CreateShareAsync(SmbShare share, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(share);
            const string sql = "INSERT INTO smb_shares (id, name, name_folded, container_id, path, folder_object_id, client_networks, read_only, accounts, guest_access, " +
                "encryption, write_through_always, last_client_address, last_client_utc, created_utc, last_update_utc) VALUES (@id, @name, @folded, @cid, @path, @folder, " +
                "@networks, @ro, @accounts, @guest, @enc, @wt, NULL, NULL, @created, @updated);";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                AddShare(cmd, share);
                cmd.Parameters.AddWithValue("created", Converters.AsUtc(share.CreatedUtc));
                await ExecuteUniqueAsync(cmd, "An SMB share named '" + share.Name + "' exists already. Choose another name.", token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> UpdateShareAsync(SmbShare share, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(share);
            const string sql = "UPDATE smb_shares SET name = @name, name_folded = @folded, container_id = @cid, path = @path, folder_object_id = @folder, " +
                "client_networks = @networks, read_only = @ro, accounts = @accounts, guest_access = @guest, encryption = @enc, write_through_always = @wt, " +
                "last_update_utc = @updated WHERE id = @id;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                AddShare(cmd, share);
                return await ExecuteUniqueAsync(cmd, "An SMB share named '" + share.Name + "' exists already. Choose another name.", token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task TouchShareAsync(string id, string address, DateTime utc, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            ArgumentNullException.ThrowIfNull(address);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE smb_shares SET last_client_address = @a, last_client_utc = @t WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("a", address);
                cmd.Parameters.AddWithValue("t", Converters.AsUtc(utc));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteShareAsync(string id, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM smb_shares WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<List<SmbAccountRecord>> ListAccountsAsync(CancellationToken token = default)
        {
            List<SmbAccountRecord> ret = new List<SmbAccountRecord>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _AccountColumns + " FROM smb_accounts LIMIT " + ISmbMethods.MaxRecords + ";"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) ret.Add(ReadAccount(reader));
            }
            return ret;
        }

        /// <inheritdoc />
        public async Task<SmbAccountRecord?> ReadAccountAsync(string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _AccountColumns + " FROM smb_accounts WHERE name_folded = @n;"))
            {
                cmd.Parameters.AddWithValue("n", Fold(name));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return ReadAccount(reader);
                }
            }
            return null;
        }

        /// <inheritdoc />
        public async Task CreateAccountAsync(SmbAccountRecord account, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            const string sql = "INSERT INTO smb_accounts (name, name_folded, uid, gid, groups, nt_hash, password_set_utc, created_utc, last_update_utc) " +
                "VALUES (@name, @folded, @uid, @gid, @groups, @hash, @pwset, @created, @updated);";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                AddAccount(cmd, account);
                cmd.Parameters.AddWithValue("created", Converters.AsUtc(account.CreatedUtc));
                await ExecuteUniqueAsync(cmd, "An SMB account named '" + account.Name + "' exists already. Choose another name.", token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> UpdateAccountAsync(SmbAccountRecord account, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            const string sql = "UPDATE smb_accounts SET name = @name, uid = @uid, gid = @gid, groups = @groups, nt_hash = @hash, password_set_utc = @pwset, " +
                "last_update_utc = @updated WHERE name_folded = @folded;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                AddAccount(cmd, account);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAccountAsync(string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM smb_accounts WHERE name_folded = @n;"))
            {
                cmd.Parameters.AddWithValue("n", Fold(name));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<string> EnsureAccountKeyAsync(string candidate, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            // Whichever controller writes first wins; every other reads the same key back.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH ins AS (INSERT INTO smb_secrets (name, value) VALUES (@n, @v) ON CONFLICT (name) DO NOTHING RETURNING value) " +
                "SELECT value FROM ins UNION ALL SELECT value FROM smb_secrets WHERE name = @n LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("n", _AccountKeyName);
                cmd.Parameters.AddWithValue("v", candidate);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value as string ?? candidate;
            }
        }

        #endregion

        #region Private-Methods

        private static string Fold(string name)
        {
            return name.ToUpperInvariant();
        }

        private static void AddShare(NpgsqlCommand cmd, SmbShare share)
        {
            cmd.Parameters.AddWithValue("id", share.Id);
            cmd.Parameters.AddWithValue("name", share.Name);
            cmd.Parameters.AddWithValue("folded", Fold(share.Name));
            cmd.Parameters.AddWithValue("cid", share.ContainerId);
            cmd.Parameters.AddWithValue("path", share.Path);
            cmd.Parameters.AddWithValue("folder", share.FolderObjectId);
            cmd.Parameters.Add(new NpgsqlParameter("networks", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = share.ClientNetworks.ToArray() });
            cmd.Parameters.AddWithValue("ro", share.ReadOnly);
            cmd.Parameters.Add(new NpgsqlParameter("accounts", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = share.Accounts != null ? share.Accounts.ToArray() : DBNull.Value });
            cmd.Parameters.AddWithValue("guest", share.GuestAccess.ToString());
            cmd.Parameters.AddWithValue("enc", share.Encryption.ToString());
            cmd.Parameters.AddWithValue("wt", share.WriteThroughAlways);
            cmd.Parameters.AddWithValue("updated", Converters.AsUtc(share.LastUpdateUtc));
        }

        private static void AddAccount(NpgsqlCommand cmd, SmbAccountRecord account)
        {
            cmd.Parameters.AddWithValue("name", account.Name);
            cmd.Parameters.AddWithValue("folded", Fold(account.Name));
            cmd.Parameters.AddWithValue("uid", account.Uid);
            cmd.Parameters.AddWithValue("gid", account.Gid);
            cmd.Parameters.Add(new NpgsqlParameter("groups", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = account.Groups.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Text) { Value = (object?)account.EncryptedNtHash ?? DBNull.Value });
            cmd.Parameters.Add(Converters.TimestampParam("pwset", account.PasswordSetUtc));
            cmd.Parameters.AddWithValue("updated", Converters.AsUtc(account.LastUpdateUtc));
        }

        private static async Task<int> ExecuteUniqueAsync(NpgsqlCommand cmd, string conflict, CancellationToken token)
        {
            try
            {
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == _UniqueViolation)
            {
                throw new InvalidOperationException(conflict, ex);
            }
        }

        private static SmbShare ReadShare(NpgsqlDataReader reader)
        {
            return new SmbShare
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                ContainerName = reader.GetString(2),
                ContainerId = reader.GetString(3),
                Path = reader.GetString(4),
                FolderObjectId = reader.GetInt64(5),
                ClientNetworks = new List<string>(reader.GetFieldValue<string[]>(6)),
                ReadOnly = reader.GetBoolean(7),
                Accounts = reader.IsDBNull(8) ? null : new List<string>(reader.GetFieldValue<string[]>(8)),
                GuestAccess = Enum.TryParse(reader.GetString(9), out SmbGuestAccessEnum guest) ? guest : SmbGuestAccessEnum.None,
                Encryption = Enum.TryParse(reader.GetString(10), out SmbEncryptionEnum encryption) ? encryption : SmbEncryptionEnum.Preferred,
                WriteThroughAlways = reader.GetBoolean(11),
                LastClientAddress = reader.IsDBNull(12) ? null : reader.GetString(12),
                LastClientUtc = reader.IsDBNull(13) ? null : DateTime.SpecifyKind(reader.GetDateTime(13), DateTimeKind.Utc),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(14), DateTimeKind.Utc),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(15), DateTimeKind.Utc)
            };
        }

        private static SmbAccountRecord ReadAccount(NpgsqlDataReader reader)
        {
            return new SmbAccountRecord
            {
                Name = reader.GetString(0),
                Uid = reader.GetInt64(1),
                Gid = reader.GetInt64(2),
                Groups = new List<long>(reader.GetFieldValue<long[]>(3)),
                EncryptedNtHash = reader.IsDBNull(4) ? null : reader.GetString(4),
                PasswordSetUtc = reader.IsDBNull(5) ? null : DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(7), DateTimeKind.Utc)
            };
        }

        #endregion
    }
}
