namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// Break delivery between controllers. The requester writes a row to <c>fs_break_requests</c> and notifies; the controller
    /// whose instance owns the open claims the row, runs its instance's break handler, writes the result, and notifies back.
    /// Lost notifications are covered by polling on both sides: the requester reads the row every <see cref="PollIntervalMs"/>,
    /// and the owner sweeps unclaimed requests on every renewal.
    /// </summary>
    public sealed partial class PostgresqlCifsSharedStateStore
    {
        #region Public-Methods

        /// <inheritdoc />
        public async Task<OpenCifsSharedBreakResult> SendBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = _Clock.GetUtcNow();
            if (!await IsLiveAsync(request.TargetInstanceId, now, cancellationToken).ConfigureAwait(false))
                return Unavailable(request);

            IOpenCifsSharedStateBreakHandler? local;
            if (_Handlers.TryGetValue(request.TargetInstanceId, out local))
                return await local.HandleBreakAsync(request, cancellationToken).ConfigureAwait(false);

            await EnsureListeningAsync(cancellationToken).ConfigureAwait(false);
            long id;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH ins AS (INSERT INTO fs_break_requests (target_instance_id, target_open_id, volume_id, file_id, break_caching, requester_instance_id, created_utc) " +
                "VALUES (@ti, @to, @v, @f, @bc, @ri, @now) RETURNING id) SELECT id, pg_notify(@ch, 'b|' || id || '|' || @ti) FROM ins;"))
            {
                FileStateSql.AddText(cmd, "ti", request.TargetInstanceId);
                FileStateSql.AddText(cmd, "to", request.TargetOpenId);
                FileStateSql.AddText(cmd, "v", request.File.VolumeId);
                FileStateSql.AddLong(cmd, "f", unchecked((long)request.File.FileId));
                cmd.Parameters.AddWithValue("bc", unchecked((int)(uint)request.BreakCaching));
                FileStateSql.AddText(cmd, "ri", request.RequesterInstanceId);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddText(cmd, "ch", FileStateSql.Channel);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    id = reader.GetInt64(0);
                }
            }

            TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _PendingBreaks[id] = done;
            try
            {
                while (true)
                {
                    OpenCifsSharedBreakResult? result = await ReadBreakResultAsync(id, request, cancellationToken).ConfigureAwait(false);
                    if (result != null) return result;
                    if (!await IsLiveAsync(request.TargetInstanceId, _Clock.GetUtcNow(), cancellationToken).ConfigureAwait(false))
                        return Unavailable(request);
                    try
                    {
                        await done.Task.WaitAsync(TimeSpan.FromMilliseconds(_PollIntervalMs), cancellationToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        // Read the row again: a notification may have been lost.
                    }
                }
            }
            finally
            {
                _PendingBreaks.TryRemove(id, out _);
                await DeleteBreakRequestAsync(id).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static OpenCifsSharedBreakResult Unavailable(OpenCifsSharedBreakRequest request)
        {
            return new OpenCifsSharedBreakResult(request.TargetOpenId, OpenCifsSharedBreakOutcome.InstanceUnavailable, Smb2LeaseState.None);
        }

        private async Task<bool> IsLiveAsync(string instanceId, DateTimeOffset now, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT EXISTS (SELECT 1 FROM fs_state_instances WHERE protocol = @p AND instance_id = @i AND expires_utc > @now);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "i", instanceId);
                FileStateSql.AddTime(cmd, "now", now);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        private async Task<OpenCifsSharedBreakResult?> ReadBreakResultAsync(long id, OpenCifsSharedBreakRequest request, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT outcome, remaining_caching FROM fs_break_requests WHERE id = @id AND completed_utc IS NOT NULL;"))
            {
                FileStateSql.AddLong(cmd, "id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    OpenCifsSharedBreakOutcome outcome = (OpenCifsSharedBreakOutcome)reader.GetInt32(0);
                    Smb2LeaseState remaining = reader.IsDBNull(1) ? Smb2LeaseState.None : (Smb2LeaseState)unchecked((uint)reader.GetInt32(1));
                    return new OpenCifsSharedBreakResult(request.TargetOpenId, outcome, remaining);
                }
            }
        }

        private async Task DeleteBreakRequestAsync(long id)
        {
            try
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_break_requests WHERE id = @id;"))
                {
                    FileStateSql.AddLong(cmd, "id", id);
                    await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (NpgsqlException ex)
            {
                // The janitor purges it later (PurgeBreakRequestsAsync).
                _Logging?.Warn(_Header + "could not remove break request " + id + ": " + ex.Message);
            }
        }

        private async Task SweepBreakRequestsAsync(CancellationToken token)
        {
            if (_Handlers.IsEmpty) return;
            string[] local = new List<string>(_Handlers.Keys).ToArray();
            List<long> ids = new List<long>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT id FROM fs_break_requests WHERE claimed_utc IS NULL AND target_instance_id = ANY(@ids) ORDER BY id;"))
            {
                FileStateSql.AddTextArray(cmd, "ids", local);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetInt64(0));
                }
            }
            foreach (long id in ids)
            {
                long captured = id;
                _ = Task.Run(() => HandleBreakRequestSafeAsync(captured));
            }
        }

        private async Task HandleBreakRequestSafeAsync(long id)
        {
            try
            {
                await HandleBreakRequestAsync(id, _Stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutting down.
            }
            catch (ObjectDisposedException)
            {
                // Shutting down.
            }
            catch (Exception ex) when (ex is NpgsqlException || ex is InvalidOperationException || ex is ArgumentException)
            {
                _Logging?.Warn(_Header + "break request " + id + " failed: " + ex.Message);
            }
        }

        private async Task HandleBreakRequestAsync(long id, CancellationToken token)
        {
            OpenCifsSharedBreakRequest? request = null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_break_requests SET claimed_utc = @now WHERE id = @id AND claimed_utc IS NULL " +
                "RETURNING target_instance_id, target_open_id, volume_id, file_id, break_caching, requester_instance_id;"))
            {
                FileStateSql.AddLong(cmd, "id", id);
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        OpenCifsSharedFileKey file = new OpenCifsSharedFileKey(reader.GetString(2), unchecked((ulong)reader.GetInt64(3)));
                        request = new OpenCifsSharedBreakRequest(file, reader.GetString(1), reader.GetString(0), (Smb2LeaseState)unchecked((uint)reader.GetInt32(4)), FileStateSql.ReadNullableText(reader, 5));
                    }
                }
            }
            if (request == null) return;

            OpenCifsSharedBreakResult result;
            IOpenCifsSharedStateBreakHandler? handler;
            if (!_Handlers.TryGetValue(request.TargetInstanceId, out handler))
            {
                result = Unavailable(request);
            }
            else
            {
                try
                {
                    result = await handler.HandleBreakAsync(request, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
                {
                    _Logging?.Warn(_Header + "break handler for " + request.TargetInstanceId + " failed: " + ex.Message);
                    result = Unavailable(request);
                }
            }

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_break_requests SET completed_utc = @now, outcome = @o, remaining_caching = @r WHERE id = @id; SELECT pg_notify(@ch, @payload);"))
            {
                FileStateSql.AddLong(cmd, "id", id);
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                cmd.Parameters.AddWithValue("o", (int)result.Outcome);
                cmd.Parameters.AddWithValue("r", unchecked((int)(uint)result.RemainingCaching));
                FileStateSql.AddText(cmd, "ch", FileStateSql.Channel);
                FileStateSql.AddText(cmd, "payload", "d|" + id.ToString(CultureInfo.InvariantCulture));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
