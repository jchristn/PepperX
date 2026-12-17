namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// Random floods against an audit queue, compared with a list of what was posted. Some tenants are quiet: they stay below
    /// every limit, so each of their events has to be stored with all its details, and they never wait.
    /// </summary>
    internal sealed class AuditQueueModel
    {
        private const int _Shares = 12;
        private static readonly AuditEventTypeEnum[] _Types = new AuditEventTypeEnum[]
        {
            AuditEventTypeEnum.AuthorizationDenied, AuditEventTypeEnum.AuthorizationBypass, AuditEventTypeEnum.AuthFailure, AuditEventTypeEnum.RateLimited,
            AuditEventTypeEnum.CredentialUsed, AuditEventTypeEnum.ScriptManaged, AuditEventTypeEnum.ObjectVersionDeleted
        };

        private readonly Random _Random;
        private readonly AuditQueueOptions _Options;
        private readonly AuditQueue _Queue;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, long> _Posted = new Dictionary<string, long>();
        private readonly Dictionary<string, long> _Stored = new Dictionary<string, long>();
        private readonly Dictionary<string, long> _Quiet = new Dictionary<string, long>();
        private readonly HashSet<string> _Ids = new HashSet<string>();
        private readonly List<Task> _Searches = new List<Task>();
        private readonly int _Bound;
        private int _Mode = 0;
        private int _Number = 0;
        private string? _Problem = null;

        internal AuditQueueModel(int seed)
        {
            _Random = new Random(seed);
            _Options = new AuditQueueOptions();
            _Options.Window = TimeSpan.FromMilliseconds(_Random.Next(2) == 0 ? 20 : 60000);
            _Options.DetailLimit = 30;
            _Options.KindLimit = 4;
            _Options.CallerLimit = 60;
            _Options.CallerReserve = 10;
            _Options.ShareLimit = 100;
            _Options.ShareReserve = 25;
            _Options.SummaryLimit = 30;
            _Options.TotalLimit = _Random.Next(2) == 0 ? 400 : 5000;
            _Options.BatchSize = 1 + _Random.Next(20);
            _Options.RetryPause = TimeSpan.FromMilliseconds(1);
            _Queue = new AuditQueue(_Options, StoreAsync);

            // The total and each share's two reserves, or every share at twice its two limits. An event has up to 3 units, so a
            // limit can be passed by 2. And the summaries: one for each caller that has one, and one for each type and tenant.
            int details = Math.Min(_Options.TotalLimit + _Shares * 2 * (_Options.ShareReserve + 2), _Shares * 4 * (_Options.ShareLimit + 2));
            _Bound = details + _Shares * _Options.SummaryLimit + _Types.Length * 20;
        }

        /// <summary>
        /// Run it.
        /// </summary>
        /// <param name="steps">Steps.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What is wrong, or null.</returns>
        internal async Task<string?> RunAsync(int steps, CancellationToken token)
        {
            for (int step = 0; step < steps && _Problem == null; step++)
            {
                int kind = _Random.Next(10);
                if (kind < 6) Flood();
                else if (kind == 6) Volatile.Write(ref _Mode, _Random.Next(4));
                else if (kind == 7) await SearchAsync(token).ConfigureAwait(false);
                else if (kind == 8) await AbandonAsync().ConfigureAwait(false);
                else await Task.Delay(_Random.Next(4), token).ConfigureAwait(false);
                if (_Random.Next(3) == 0) Whisper();
                int units = _Queue.Units;
                if (units > _Bound) _Problem = units + " units wait, more than " + _Bound;
            }

            Volatile.Write(ref _Mode, 0);
            await _Queue.FlushAsync(null, token).WaitAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
            await Task.WhenAll(_Searches).WaitAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
            if (_Queue.Units != 0) _Problem ??= _Queue.Units + " units are left";
            lock (_Sync)
            {
                foreach (KeyValuePair<string, long> posted in _Posted)
                {
                    _Stored.TryGetValue(posted.Key, out long stored);
                    if (stored != posted.Value) _Problem ??= posted.Key + ": posted " + posted.Value + ", stored " + stored;
                }

                if (_Stored.Count != _Posted.Count) _Problem ??= "records of a tenant and type without events";
                foreach (KeyValuePair<string, long> quiet in _Quiet)
                {
                    if (quiet.Value != 0) _Problem ??= "a quiet caller's event is not listed: " + quiet.Key;
                }
            }

            return _Problem;
        }

        /// <summary>
        /// The number of events a record stands for.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <returns>1 or more.</returns>
        internal static long CountOf(AuditRecord record)
        {
            Match match = Regex.Match(record.DenialReason ?? record.BypassReason ?? record.StatusDescription ?? String.Empty, " \\(([0-9]+) times, (?:also with other details, )?last at [^)]+\\)$");
            return match.Success ? Int64.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
        }

        private static string KeyOf(AuditRecord record)
        {
            return (record.TenantId ?? "(none)") + " " + record.EventType;
        }

        // Tenants 0 to 3, refused attempts on them, administrators, and anonymous addresses make noise.
        private void Flood()
        {
            int who = _Random.Next(4);
            string tenant = "ten_" + _Random.Next(4).ToString(CultureInfo.InvariantCulture);
            int callers = 1 + _Random.Next(60);
            int count = 1 + _Random.Next(400);
            int different = 1 + _Random.Next(300);
            AuditEventTypeEnum type = _Types[_Random.Next(_Types.Length)];
            for (int i = 0; i < count; i++)
            {
                if (_Random.Next(5) == 0) type = _Types[_Random.Next(_Types.Length)];
                AuditRecord record = AuditRecordFactory.System(type, tenant, "noise " + _Random.Next(different).ToString(CultureInfo.InvariantCulture));
                string caller = _Random.Next(callers).ToString(CultureInfo.InvariantCulture);
                record.SourceIp = "10.0.0." + caller;
                record.RequestType = "T" + _Random.Next(8).ToString(CultureInfo.InvariantCulture);
                if (_Random.Next(20) == 0) record.UrlPath = "/" + new string('x', 2000);
                record.AuthenticationResult = who == 0 || who == 2 ? AuthenticationResultEnum.Success : AuthenticationResultEnum.Invalid;
                if (who == 0) record.PrincipalId = "usr_" + caller;
                if (who == 1) record.CredentialId = "crd_" + caller;
                if (who == 2)
                {
                    record.PrincipalType = PrincipalTypeEnum.Administrator;
                    record.PrincipalId = caller == "0" ? null : "adm_" + caller;
                    if (_Random.Next(3) == 0) record.TenantId = null;
                }

                if (who == 3) record.TenantId = null;
                Post(record);
            }
        }

        // Tenants 4 and 5 and their keys: a few events, always fewer than any limit, and then everything of them is stored.
        private void Whisper()
        {
            string tenant = "ten_" + (4 + _Random.Next(2)).ToString(CultureInfo.InvariantCulture);
            bool refused = _Random.Next(2) == 0;
            AuditRecord record = AuditRecordFactory.System(_Types[_Random.Next(_Types.Length)], tenant, "quiet " + (_Number++).ToString(CultureInfo.InvariantCulture));
            record.SourceIp = "10.0.0.1";
            record.AuthenticationResult = refused ? AuthenticationResultEnum.Invalid : AuthenticationResultEnum.Success;
            if (refused) record.CredentialId = "crd_" + _Number.ToString(CultureInfo.InvariantCulture);
            else record.PrincipalId = "usr_" + _Number.ToString(CultureInfo.InvariantCulture);
            lock (_Sync)
            {
                int waiting = 0;
                foreach (KeyValuePair<string, long> quiet in _Quiet)
                {
                    if (quiet.Value != 0) waiting++;
                }

                if (waiting >= _Options.ShareReserve) return;
                _Quiet[tenant + " " + record.StatusDescription] = 1;
            }

            Post(record);
            if (!_Queue.WaitAsync(AuditQueueSource.Of(record), CancellationToken.None).IsCompleted) _Problem ??= "a quiet caller waits";
        }

        private void Post(AuditRecord record)
        {
            string key = KeyOf(record);
            lock (_Sync)
            {
                _Posted.TryGetValue(key, out long count);
                _Posted[key] = count + 1;
            }

            _Queue.Post(record);
        }

        // What was posted before a search that ends is stored. Runs on while the store is down.
        private Task SearchAsync(CancellationToken token)
        {
            string? tenant = _Random.Next(3) == 0 ? null : "ten_" + _Random.Next(6).ToString(CultureInfo.InvariantCulture);
            Dictionary<string, long> before;
            lock (_Sync) before = new Dictionary<string, long>(_Posted);
            Task flush = _Queue.FlushAsync(tenant, token);
            _Searches.Add(Task.Run(
                async () =>
                {
                    await flush.ConfigureAwait(false);
                    lock (_Sync)
                    {
                        foreach (KeyValuePair<string, long> posted in before)
                        {
                            if (tenant != null && !posted.Key.StartsWith(tenant + " ", StringComparison.Ordinal)) continue;
                            _Stored.TryGetValue(posted.Key, out long stored);
                            if (stored < posted.Value) _Problem ??= "a search of " + (tenant ?? "all") + " ended with " + stored + " of " + posted.Value + " events of " + posted.Key;
                        }
                    }
                },
                token));
            return Volatile.Read(ref _Mode) < 2 ? Task.WhenAny(flush, Task.Delay(20, token)) : Task.CompletedTask;
        }

        private async Task AbandonAsync()
        {
            for (int i = 0; i < 5; i++)
            {
                using (CancellationTokenSource limit = new CancellationTokenSource(1))
                {
                    try
                    {
                        await _Queue.FlushAsync(_Random.Next(2) == 0 ? null : "ten_0", limit.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }

        // 0: fast. 1: slow. 2: takes a part of some batches. 3: down.
        private async Task<IReadOnlyList<AuditRecord>> StoreAsync(IReadOnlyList<AuditRecord> records)
        {
            int mode = Volatile.Read(ref _Mode);
            if (mode == 1) await Task.Delay(2).ConfigureAwait(false);
            if (mode == 3) return records;
            int take = mode == 2 ? records.Count / 2 : records.Count;
            List<AuditRecord> rest = new List<AuditRecord>();
            lock (_Sync)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    AuditRecord record = records[i];
                    if (i >= take)
                    {
                        rest.Add(record);
                        continue;
                    }

                    if (!_Ids.Add(record.Id)) _Problem ??= "a record was stored twice";
                    string key = KeyOf(record);
                    _Stored.TryGetValue(key, out long count);
                    _Stored[key] = count + CountOf(record);
                    string name = record.TenantId + " " + record.StatusDescription;
                    if (_Quiet.ContainsKey(name)) _Quiet[name] = 0;
                }
            }

            return rest;
        }
    }
}
