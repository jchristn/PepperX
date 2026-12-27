namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;

    /// <summary>
    /// Finds caching grants of the whole cluster in <c>fs_caching_grants</c>.
    /// <para>
    /// Which containers can have grants (those with an SMB share, an NFS export, or a grant), and of which protocols, is remembered for
    /// at most <see cref="KnownFor"/>, and read again only when a write asks. A share or export grants nothing until every controller
    /// has had twice that long to learn of it (<see cref="NewShareWait"/>), so no controller misses a grant.
    /// </para>
    /// </summary>
    public sealed class PostgresqlCachingGrantIndex : ICachingGrantIndex
    {
        #region Public-Members

        /// <summary>
        /// How long the containers that can have grants are remembered. The next set is fetched in the background after half of it.
        /// </summary>
        public static readonly TimeSpan KnownFor = TimeSpan.FromSeconds(1);

        /// <summary>
        /// How long after a controller learned of a share or export it begins to grant caching in it.
        /// </summary>
        public static readonly TimeSpan NewShareWait = TimeSpan.FromSeconds(2);

        #endregion

        #region Private-Members

        private const int _Nfs = 1;
        private const int _Smb = 2;
        // Distinct containers by one index probe each, however many grants there are. The second column says of which protocols.
        private const string _Containers =
            "WITH RECURSIVE g(p, c) AS (SELECT v.p, (SELECT min(f.container_id) FROM fs_caching_grants f WHERE f.protocol = v.p AND f.object_id IS NOT NULL) FROM (VALUES ('Nfs'), ('Smb')) AS v(p) " +
            "UNION ALL SELECT g.p, (SELECT min(n.container_id) FROM fs_caching_grants n WHERE n.protocol = g.p AND n.object_id IS NOT NULL AND n.container_id > g.c) FROM g WHERE g.c IS NOT NULL) " +
            "SELECT container_id, 2 FROM smb_shares UNION SELECT container_id, 1 FROM nfs_exports UNION SELECT c, CASE p WHEN 'Nfs' THEN 1 ELSE 2 END FROM g WHERE c IS NOT NULL;";
        private const string _Held = "EXISTS (SELECT 1 FROM fs_caching_grants g WHERE g.container_id = @c AND g.object_id = ";
        // A key's object is always told, so that it is found again after the change. Folders matter only while something is held.
        private const string _Find =
            "WITH held AS MATERIALIZED (SELECT EXISTS (SELECT 1 FROM fs_caching_grants WHERE container_id = @c AND object_id IS NOT NULL) AS some) " +
            "SELECT n.i::int, false, o.oid, held.some AND " + _Held + "o.oid) FROM held CROSS JOIN unnest(@names, @folders) WITH ORDINALITY AS n(name, folder, i) " +
            "CROSS JOIN LATERAL (SELECT CASE WHEN n.folder AND NOT held.some THEN NULL WHEN length(n.name) = 0 THEN (SELECT root_object_id FROM containers WHERE id = @c) " +
            "ELSE pepperx_resolve(@c, n.name, 0::smallint, false) END) AS o(oid) WHERE o.oid IS NOT NULL " +
            "UNION ALL SELECT 0, false, u.oid, held.some AND " + _Held + "u.oid) FROM held CROSS JOIN unnest(@ids) AS u(oid) " +
            "UNION ALL SELECT 0, true, e.parent_id, true FROM held JOIN entries e ON held.some AND e.object_id = ANY(@ids) AND e.container_id = @c AND NOT e.is_marker " +
            "WHERE " + _Held + "e.parent_id);";
        private readonly NpgsqlDataSource _DataSource;
        private readonly object _Lock = new object();
        private Dictionary<string, int>? _Known = null;
        private long _KnownAt = 0;
        private Task? _Reading = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <exception cref="ArgumentNullException">DataSource is null.</exception>
        public PostgresqlCachingGrantIndex(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public ValueTask<bool> MayHoldAsync(string containerId, FileStateProtocolEnum? except, CancellationToken token)
        {
            Dictionary<string, int>? known;
            long age;
            lock (_Lock)
            {
                known = _Known;
                age = Environment.TickCount64 - _KnownAt;
            }
            if (known == null || age >= KnownFor.TotalMilliseconds) return new ValueTask<bool>(ReadAsync(containerId, except, token));
            if (age >= KnownFor.TotalMilliseconds / 2) _ = StartReading();
            return new ValueTask<bool>(Holds(known, containerId, except));
        }

        /// <inheritdoc/>
        public async Task<List<CachingTarget>> FindAsync(string containerId, IReadOnlyCollection<string> keys, IReadOnlyCollection<long> objectIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(objectIds);
            List<string> names = new List<string>(keys);
            List<string> folders = new List<string>();
            Dictionary<string, int> places = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                foreach (string folder in FoldersOf(key))
                    if (places.TryAdd(folder, names.Count + folders.Count + 1)) folders.Add(folder);
            }
            names.AddRange(folders);
            bool[] isFolder = new bool[names.Count];
            for (int i = keys.Count; i < isFolder.Length; i++) isFolder[i] = true;

            List<CachingTarget> found = new List<CachingTarget>();
            Dictionary<int, CachingTarget> listings = new Dictionary<int, CachingTarget>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(_Find))
            {
                cmd.Parameters.AddWithValue("c", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Array("names", names));
                cmd.Parameters.Add(new NpgsqlParameter("folders", NpgsqlDbType.Array | NpgsqlDbType.Boolean) { Value = isFolder });
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = new List<long>(objectIds).ToArray() });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        int place = reader.GetInt32(0);
                        if (place > keys.Count) listings[place] = new CachingTarget(reader.GetInt64(2), true, reader.GetBoolean(3));
                        else found.Add(new CachingTarget(reader.GetInt64(2), reader.GetBoolean(1), reader.GetBoolean(3)));
                    }
                }
            }
            if (listings.Count == 0) return found;
            HashSet<int> used = new HashSet<int>();
            foreach (string key in keys)
            {
                foreach (string folder in FoldersOf(key))
                {
                    if (!listings.TryGetValue(places[folder], out CachingTarget? listing)) continue;
                    if (used.Add(places[folder])) found.Add(listing);
                    break;
                }
            }
            return found;
        }

        /// <inheritdoc/>
        public async Task<List<long>> ListAsync(string containerId, CancellationToken token)
        {
            List<long> ids = new List<long>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT DISTINCT object_id FROM fs_caching_grants WHERE container_id = @c AND object_id IS NOT NULL;"))
            {
                cmd.Parameters.AddWithValue("c", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetInt64(0));
                }
            }
            return ids;
        }

        #endregion

        #region Internal-Methods

        // The folders over a key, the nearest first, each with its closing slash; the root last, as an empty name.
        internal static IEnumerable<string> FoldersOf(string key)
        {
            for (int at = key.Length - 1; at > 0;)
            {
                at = key.LastIndexOf('/', at - 1);
                if (at < 0) break;
                yield return key.Substring(0, at + 1);
            }
            yield return String.Empty;
        }

        #endregion

        #region Private-Methods

        private static bool Holds(Dictionary<string, int> known, string containerId, FileStateProtocolEnum? except)
        {
            int others = except == null ? _Nfs | _Smb : except == FileStateProtocolEnum.Nfs ? _Smb : _Nfs;
            return known.TryGetValue(containerId, out int protocols) && (protocols & others) != 0;
        }

        private async Task<bool> ReadAsync(string containerId, FileStateProtocolEnum? except, CancellationToken token)
        {
            await StartReading().WaitAsync(token).ConfigureAwait(false);
            lock (_Lock) return Holds(_Known!, containerId, except);
        }

        private Task StartReading()
        {
            lock (_Lock)
            {
                if (_Reading == null || _Reading.IsCompleted) _Reading = Task.Run(ReadContainersAsync);
                return _Reading;
            }
        }

        private async Task ReadContainersAsync()
        {
            long started = Environment.TickCount64;
            Dictionary<string, int> containers = new Dictionary<string, int>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(_Containers))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    string id = reader.GetString(0);
                    containers[id] = containers.GetValueOrDefault(id) | reader.GetInt32(1);
                }
            }
            lock (_Lock)
            {
                _Known = containers;
                _KnownAt = started;
            }
        }

        #endregion
    }
}
