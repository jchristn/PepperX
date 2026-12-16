namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The Durable-mode object versioning primitives (S3_VERSIONING_PLAN.md Model, V1, D10), run inside the caller's
    /// transaction while it holds the key's lock: retiring a key's current row to <c>Noncurrent</c>, replacing the
    /// <c>null</c> version in a suspended container, adding delete markers, and keeping the versioning counters.
    /// </summary>
    internal static class PostgresqlVersioning
    {
        /// <summary>
        /// Read a container's versioning state inside a transaction.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state; <see cref="ContainerVersioningStateEnum.Unversioned"/> for a missing container.</returns>
        internal static async Task<ContainerVersioningStateEnum> ReadStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT versioning_state FROM containers WHERE id = @cid;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Parse(value);
            }
        }

        /// <summary>
        /// Read a container's versioning state outside a transaction.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state.</returns>
        internal static async Task<ContainerVersioningStateEnum> ReadStateAsync(NpgsqlDataSource dataSource, string containerId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = dataSource.CreateCommand("SELECT versioning_state FROM containers WHERE id = @cid;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Parse(value);
            }
        }

        /// <summary>
        /// Whether a state keeps versions.
        /// </summary>
        /// <param name="state">State.</param>
        /// <returns>True for enabled or suspended.</returns>
        internal static bool IsVersioned(ContainerVersioningStateEnum state)
        {
            return state != ContainerVersioningStateEnum.Unversioned;
        }

        /// <summary>
        /// The version ID a new version (object or marker) of a key gets: generated when enabled, <c>null</c> otherwise.
        /// </summary>
        /// <param name="state">State.</param>
        /// <returns>Version ID.</returns>
        internal static string NewVersionId(ContainerVersioningStateEnum state)
        {
            return state == ContainerVersioningStateEnum.Enabled ? VersionIdGenerator.Generate() : Constants.NullVersionId;
        }

        /// <summary>
        /// Give a new version its version ID: when enabled, the caller's pre-generated ID (written into the extent's file
        /// header) is kept, otherwise one is generated; when suspended or unversioned it is <c>null</c>.
        /// </summary>
        /// <param name="extent">The new row.</param>
        /// <param name="state">The container's versioning state.</param>
        internal static void AssignVersionId(Extent extent, ContainerVersioningStateEnum state)
        {
            if (state == ContainerVersioningStateEnum.Enabled)
            {
                if (!VersionIdGenerator.IsValid(extent.VersionId)) extent.VersionId = VersionIdGenerator.Generate();
            }
            else
            {
                extent.VersionId = Constants.NullVersionId;
            }
        }

        /// <summary>
        /// Supersede a key's current rows in a versioned container (the caller holds the key's lock). A current value
        /// of any type becomes <c>Noncurrent</c> with its file or member rows intact (D10), unless it is the <c>null</c>
        /// version of a suspended container about to be replaced, or <c>keepCurrent</c> is false (a
        /// structured value a command emptied, or one whose pre-image the command already copied), which moves to
        /// <c>Deleting</c>. A delete marker is added when
        /// <paramref name="alwaysMarker"/> is set, when <paramref name="markerIfFound"/> is set and a current row was
        /// superseded, and when <paramref name="writing"/> supersedes an expired current row in an enabled container
        /// (lazy expiry, D2). In a suspended container, when a new <c>null</c> version (a write or a marker) follows, the
        /// key's existing noncurrent <c>null</c> version and <c>null</c> marker are replaced too. The versioning counters
        /// are updated here; the object counters are not (the caller applies
        /// <see cref="VersionRetireOutcome.ActiveCount"/> and <see cref="VersionRetireOutcome.ActiveBytes"/>).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="state">The container's versioning state; must be versioned.</param>
        /// <param name="scope">Which current rows to supersede.</param>
        /// <param name="writing">A new current version of the key is inserted next by the caller.</param>
        /// <param name="alwaysMarker">Add a delete marker even when nothing was current.</param>
        /// <param name="markerIfFound">Add a delete marker when a current row was superseded.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was done.</returns>
        internal static Task<VersionRetireOutcome> RetireAsync(
            NpgsqlConnection connection,
            NpgsqlTransaction tx,
            string containerId,
            string key,
            ContainerVersioningStateEnum state,
            RetireScopeEnum scope,
            bool writing,
            bool alwaysMarker,
            bool markerIfFound,
            CancellationToken token)
        {
            return RetireAsync(connection, tx, containerId, key, state, scope, writing, alwaysMarker, markerIfFound, true, token);
        }

        /// <summary>
        /// Supersede a key's current rows in a versioned container, choosing whether a current row is kept as a
        /// noncurrent version; see the overload without <paramref name="keepCurrent"/>.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="state">The container's versioning state; must be versioned.</param>
        /// <param name="scope">Which current rows to supersede.</param>
        /// <param name="writing">A new current version of the key is inserted next by the caller.</param>
        /// <param name="alwaysMarker">Add a delete marker even when nothing was current.</param>
        /// <param name="markerIfFound">Add a delete marker when a current row was superseded.</param>
        /// <param name="keepCurrent">Keep a current row as a noncurrent version; false moves it to <c>Deleting</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was done.</returns>
        internal static async Task<VersionRetireOutcome> RetireAsync(
            NpgsqlConnection connection,
            NpgsqlTransaction tx,
            string containerId,
            string key,
            ContainerVersioningStateEnum state,
            RetireScopeEnum scope,
            bool writing,
            bool alwaysMarker,
            bool markerIfFound,
            bool keepCurrent,
            CancellationToken token)
        {
            VersionRetireOutcome outcome = new VersionRetireOutcome();
            bool suspended = state == ContainerVersioningStateEnum.Suspended;
            bool replaceNullCurrent = suspended && (writing || alwaysMarker || markerIfFound);

            string filter = "";
            if (scope == RetireScopeEnum.LiveOnly) filter = " AND (expires_utc IS NULL OR expires_utc > now())";
            else if (scope == RetireScopeEnum.ExpiredOnly) filter = " AND expires_utc IS NOT NULL AND expires_utc <= now()";

            List<Extent> current = new List<Extent>();
            await using (NpgsqlCommand select = new NpgsqlCommand(
                "SELECT " + PostgresqlExtentMethods.Columns + ", (expires_utc IS NOT NULL AND expires_utc <= now()) AS lazy_expired FROM extents " +
                "WHERE container_id = @cid AND object_key = @key AND state = 'Active'" + filter + " FOR UPDATE;",
                connection, tx))
            {
                select.Parameters.AddWithValue("cid", containerId);
                select.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await select.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        current.Add(Converters.ReadExtent(reader));
                        if (reader.GetBoolean(reader.GetOrdinal("lazy_expired"))) outcome.ExpiredFound = true;
                    }
                }
            }

            foreach (Extent row in current)
            {
                outcome.PriorVersion = Math.Max(outcome.PriorVersion, row.Version);
                bool keep = keepCurrent && !(replaceNullCurrent && VersionIdGenerator.IsNullVersion(row.VersionId));
                if (keep)
                {
                    await using (NpgsqlCommand retire = new NpgsqlCommand(
                        "UPDATE extents SET state = 'Noncurrent', noncurrent_since_utc = now(), last_update_utc = now() WHERE id = @id RETURNING noncurrent_since_utc;",
                        connection, tx))
                    {
                        retire.Parameters.AddWithValue("id", row.Id);
                        object? since = await retire.ExecuteScalarAsync(token).ConfigureAwait(false);
                        row.State = ExtentStateEnum.Noncurrent;
                        row.NoncurrentSinceUtc = since is DateTime when ? DateTime.SpecifyKind(when, DateTimeKind.Utc) : DateTime.UtcNow;
                    }

                    outcome.Retired.Add(row);
                }
                else
                {
                    await using (NpgsqlCommand tomb = new NpgsqlCommand(
                        "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = @id;", connection, tx))
                    {
                        tomb.Parameters.AddWithValue("id", row.Id);
                        await tomb.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }

                    row.State = ExtentStateEnum.Deleting;
                    row.Version = row.Version + 1;
                    outcome.ReclaimedCurrent.Add(row);
                }
            }

            bool addMarker = alwaysMarker
                || (markerIfFound && current.Count > 0)
                || (writing && outcome.ExpiredFound && state == ContainerVersioningStateEnum.Enabled);

            if (suspended && (writing || addMarker))
            {
                await ReplaceNullVersionsAsync(connection, tx, containerId, key, outcome, token).ConfigureAwait(false);
            }

            if (addMarker)
            {
                if (outcome.PriorVersion < 0) outcome.PriorVersion = await ReadLatestVersionAsync(connection, tx, containerId, key, token).ConfigureAwait(false);
                Extent marker = NewMarker(containerId, key, state, outcome.PriorVersion);
                await PostgresqlExtentMethods.InsertExtentAsync(connection, tx, marker, token).ConfigureAwait(false);
                outcome.Marker = marker;
            }

            long noncurrentDelta = outcome.Retired.Count - outcome.ReclaimedVersions.Count;
            long noncurrentBytes = 0;
            foreach (Extent e in outcome.Retired) noncurrentBytes += e.SizeBytes;
            foreach (Extent e in outcome.ReclaimedVersions) noncurrentBytes -= e.SizeBytes;
            long markerDelta = (outcome.Marker != null ? 1 : 0) - outcome.MarkersRemoved;
            await AdjustCountersAsync(connection, tx, containerId, noncurrentDelta, noncurrentBytes, markerDelta, token).ConfigureAwait(false);
            return outcome;
        }

        /// <summary>
        /// Count what a retire did in the <c>pepperx_versioning_*</c> counters. Call once, after the transaction commits.
        /// </summary>
        /// <param name="outcome">Retire outcome.</param>
        /// <param name="state">The container's versioning state.</param>
        internal static void Record(VersionRetireOutcome outcome, ContainerVersioningStateEnum state)
        {
            PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionCreated, outcome.Retired.Count, state);
            if (outcome.Marker != null) PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.DeleteMarkerCreated, 1, state);
        }

        /// <summary>
        /// In a suspended container, about to give a key a new <c>null</c> version (a write, a marker, or a structured
        /// value changed by a command while its current version had a real version ID): move the key's noncurrent
        /// <c>null</c> version to <c>Deleting</c> (into <see cref="VersionRetireOutcome.ReclaimedVersions"/>) and drop
        /// its <c>null</c> delete marker (counted in <see cref="VersionRetireOutcome.MarkersRemoved"/>). Counters are
        /// the caller's.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="outcome">Outcome the reclaimed rows and removed markers are added to.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task ReplaceNullVersionsAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, VersionRetireOutcome outcome, CancellationToken token)
        {
            await using (NpgsqlCommand nulls = new NpgsqlCommand(
                "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE container_id = @cid AND object_key = @key " +
                "AND state = 'Noncurrent' AND version_id = 'null' RETURNING " + PostgresqlExtentMethods.Columns + ";", connection, tx))
            {
                nulls.Parameters.AddWithValue("cid", containerId);
                nulls.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await nulls.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) outcome.ReclaimedVersions.Add(Converters.ReadExtent(reader));
                }
            }

            await using (NpgsqlCommand markers = new NpgsqlCommand(
                "DELETE FROM extents WHERE container_id = @cid AND object_key = @key AND state = 'DeleteMarker' AND version_id = 'null';", connection, tx))
            {
                markers.Parameters.AddWithValue("cid", containerId);
                markers.Parameters.Add(PostgresqlKeys.Param("key", key));
                outcome.MarkersRemoved += await markers.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The change counter a new version written after a retire continues from.
        /// </summary>
        /// <param name="outcome">Retire outcome.</param>
        /// <returns>Prior version, or -1.</returns>
        internal static long PriorVersionAfter(VersionRetireOutcome outcome)
        {
            return outcome.Marker != null ? outcome.Marker.Version : outcome.PriorVersion;
        }

        /// <summary>
        /// Build a delete marker row (not yet inserted).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="state">Versioning state.</param>
        /// <param name="priorVersion">The key's prior change counter, or -1.</param>
        /// <returns>Marker.</returns>
        internal static Extent NewMarker(string containerId, string key, ContainerVersioningStateEnum state, long priorVersion)
        {
            DateTime now = DateTime.UtcNow;
            return new Extent
            {
                Id = IdGenerator.GenerateExtentId(),
                ContainerId = containerId,
                Key = key,
                State = ExtentStateEnum.DeleteMarker,
                IsDeleteMarker = true,
                SizeBytes = 0,
                Sha256 = String.Empty,
                StorageLocation = String.Empty,
                ValueType = ValueTypeEnum.String,
                Version = PostgresqlExtentMethods.NextVersion(0, priorVersion),
                VersionId = NewVersionId(state),
                CreatedUtc = now,
                LastUpdateUtc = now
            };
        }

        /// <summary>
        /// Apply versioning counter deltas inside a transaction, floored at zero.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="noncurrentDelta">Noncurrent version count delta.</param>
        /// <param name="noncurrentBytesDelta">Noncurrent bytes delta.</param>
        /// <param name="markerDelta">Delete marker count delta.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task AdjustCountersAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, long noncurrentDelta, long noncurrentBytesDelta, long markerDelta, CancellationToken token)
        {
            if (noncurrentDelta == 0 && noncurrentBytesDelta == 0 && markerDelta == 0) return;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "UPDATE containers SET noncurrent_version_count = GREATEST(noncurrent_version_count + @nvd, 0), " +
                "noncurrent_bytes = GREATEST(noncurrent_bytes + @nbd, 0), delete_marker_count = GREATEST(delete_marker_count + @dmd, 0) WHERE id = @cid;",
                connection, tx))
            {
                cmd.Parameters.AddWithValue("nvd", noncurrentDelta);
                cmd.Parameters.AddWithValue("nbd", noncurrentBytesDelta);
                cmd.Parameters.AddWithValue("dmd", markerDelta);
                cmd.Parameters.AddWithValue("cid", containerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The largest change counter among a key's versions (so a marker or new version continues it), or -1.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Version, or -1.</returns>
        internal static async Task<long> ReadLatestVersionAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT COALESCE(MAX(version), -1) FROM extents WHERE container_id = @cid AND object_key = @key AND state IN ('Active', 'Noncurrent', 'DeleteMarker');",
                connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? -1 : Convert.ToInt64(value);
            }
        }

        /// <summary>
        /// Promote the newest remaining version of a key after its current row was permanently removed: when the newest
        /// remaining row is a noncurrent object it becomes <c>Active</c> again; a marker stays a marker (the key stays
        /// deleted). Runs under the key's lock. Counters are adjusted here (object and versioning).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The promoted row, or null.</returns>
        internal static async Task<Extent?> PromoteAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, CancellationToken token)
        {
            Extent? newest = null;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT " + PostgresqlExtentMethods.Columns + " FROM extents WHERE container_id = @cid AND object_key = @key AND state IN ('Active', 'Noncurrent', 'DeleteMarker') " +
                "ORDER BY version_seq DESC LIMIT 1 FOR UPDATE;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) newest = Converters.ReadExtent(reader);
                }
            }

            if (newest == null || newest.State != ExtentStateEnum.Noncurrent) return null;

            await using (NpgsqlCommand promote = new NpgsqlCommand(
                "UPDATE extents SET state = 'Active', noncurrent_since_utc = NULL, version = version + 1, last_update_utc = now() WHERE id = @id;", connection, tx))
            {
                promote.Parameters.AddWithValue("id", newest.Id);
                await promote.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            newest.State = ExtentStateEnum.Active;
            newest.NoncurrentSinceUtc = null;
            newest.Version = newest.Version + 1;
            await PostgresqlExtentMethods.AdjustCountersAsync(connection, tx, containerId, 1, newest.SizeBytes, token).ConfigureAwait(false);
            await AdjustCountersAsync(connection, tx, containerId, -1, -newest.SizeBytes, 0, token).ConfigureAwait(false);
            return newest;
        }

        internal static ContainerVersioningStateEnum Parse(object? value)
        {
            if (value == null || value == DBNull.Value) return ContainerVersioningStateEnum.Unversioned;
            ContainerVersioningStateEnum state;
            if (Enum.TryParse(Convert.ToString(value), true, out state)) return state;
            return ContainerVersioningStateEnum.Unversioned;
        }
    }
}
