namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The container reconciler (W7.4). One replica at a time runs it (the server gates <see cref="ShouldRun"/> on the
    /// <see cref="LeaseName"/> lease, W14.3), every <see cref="NamespaceOptions.ReconcileIntervalSeconds"/> (default
    /// 60). Each pass:
    /// <list type="number">
    /// <item>finishes or rolls back records left <c>Provisioning</c> or <c>Deleting</c> for longer than
    /// <see cref="NamespaceOptions.PendingGraceSeconds"/>, by whether the backend container exists;</item>
    /// <item>lists every backend container with the backend prefix and reports those with no mapping as
    /// <see cref="ReconcileFindingKindEnum.Orphaned"/>;</item>
    /// <item>reports active mappings with the backend prefix whose backend container is gone as
    /// <see cref="ReconcileFindingKindEnum.MissingBackend"/>.</item>
    /// </list>
    /// It never deletes backend data. Actions are audited each time; standing findings (orphans, missing backends) are
    /// audited and counted when first seen and listed in <see cref="Findings"/> while they last. Thread-safe.
    /// </summary>
    public sealed class ContainerReconciler : IAsyncDisposable, IDisposable
    {
        /// <summary>
        /// The lease the server holds while this replica reconciles.
        /// </summary>
        public const string LeaseName = "reconciler";

        /// <summary>
        /// Gate checked before each pass, or null to always run.
        /// </summary>
        public Func<bool>? ShouldRun { get; set; } = null;

        /// <summary>
        /// Snapshot and backup ownership (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), or null. When set, finishing an
        /// interrupted delete first records the owner of every snapshot and backup the node still holds of the container.
        /// </summary>
        public OwnershipService? Ownership { get; set; } = null;

        /// <summary>
        /// Delay before the first pass after <see cref="Start"/>. Default 15 seconds; minimum 0.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public TimeSpan InitialDelay
        {
            get
            {
                return _InitialDelay;
            }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(InitialDelay), "InitialDelay cannot be negative.");
                _InitialDelay = value;
            }
        }

        /// <summary>
        /// Passes completed.
        /// </summary>
        public long Passes
        {
            get
            {
                return Interlocked.Read(ref _Passes);
            }
        }

        /// <summary>
        /// Standing findings (orphans and missing backends) as of the last pass, oldest first. A copy; never null.
        /// </summary>
        public List<ReconcileFinding> Findings
        {
            get
            {
                lock (_Lock)
                {
                    List<ReconcileFinding> list = new List<ReconcileFinding>(_Standing.Values);
                    list.Sort((a, b) => a.DetectedUtc.CompareTo(b.DetectedUtc));
                    return list;
                }
            }
        }

        private const string _Header = "[ContainerReconciler] ";
        private const int _Batch = 500;
        private readonly DatabaseDriverBase _Database;
        private readonly IBackendContainerClient _Backend;
        private readonly NamespaceOptions _Options;
        private readonly ContainerNamespaceService? _Namespace;
        private readonly AuditService? _Audit;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private readonly object _Lock = new object();
        private readonly SemaphoreSlim _PassLock = new SemaphoreSlim(1, 1);
        private Dictionary<string, ReconcileFinding> _Standing = new Dictionary<string, ReconcileFinding>(StringComparer.Ordinal);
        private TimeSpan _InitialDelay = TimeSpan.FromSeconds(15);
        private CancellationTokenSource? _Cancel = null;
        private Task? _Loop = null;
        private long _Passes = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="backend">Backend client.</param>
        /// <param name="options">Options, or null for defaults.</param>
        /// <param name="ns">Namespace service whose caches are invalidated after a change, or null.</param>
        /// <param name="audit">Audit service, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ContainerReconciler(DatabaseDriverBase database, IBackendContainerClient backend, NamespaceOptions? options = null, ContainerNamespaceService? ns = null, AuditService? audit = null, LoggingModule? logging = null, Func<DateTime>? clock = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _Options = options ?? ns?.Options ?? new NamespaceOptions();
            _Namespace = ns;
            _Audit = audit;
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// Start the background loop. Calling it again does nothing.
        /// </summary>
        public void Start()
        {
            lock (_Lock)
            {
                if (_Loop != null) return;
                _Cancel = new CancellationTokenSource();
                CancellationToken token = _Cancel.Token;
                _Loop = Task.Run(() => LoopAsync(token));
            }
        }

        /// <summary>
        /// Run one pass now (passes never overlap).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Every finding of this pass: actions taken and standing findings. Never null.</returns>
        /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
        public async Task<List<ReconcileFinding>> RunOnceAsync(CancellationToken token = default)
        {
            await _PassLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<ReconcileFinding> findings = new List<ReconcileFinding>();
                await ResolvePendingAsync(findings, token).ConfigureAwait(false);
                await FindStandingAsync(findings, token).ConfigureAwait(false);
                await ReportCountsAsync(token).ConfigureAwait(false);
                Interlocked.Increment(ref _Passes);
                return findings;
            }
            finally
            {
                _PassLock.Release();
            }
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            Task? loop;
            CancellationTokenSource? cancel;
            lock (_Lock)
            {
                loop = _Loop;
                cancel = _Cancel;
                _Loop = null;
                _Cancel = null;
            }

            if (cancel == null) return;
            cancel.Cancel();
            if (loop != null)
            {
                try
                {
                    await loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            cancel.Dispose();
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        private async Task ResolvePendingAsync(List<ReconcileFinding> findings, CancellationToken token)
        {
            DateTime before = _Clock() - TimeSpan.FromSeconds(_Options.PendingGraceSeconds);
            List<FrontendContainer> pending = await _Database.Containers.ListPendingAsync(before, 1000, token).ConfigureAwait(false);
            foreach (FrontendContainer container in pending)
            {
                token.ThrowIfCancellationRequested();
                BackendResult exists = await _Backend.ExistsAsync(container.BackendName, token).ConfigureAwait(false);
                if (exists.Outcome == BackendOutcomeEnum.Unavailable)
                {
                    _Logging?.Warn(_Header + "could not check " + container.BackendName + " for " + container.Id + ": " + exists.Message);
                    continue;
                }

                bool present = exists.Outcome == BackendOutcomeEnum.Success;
                bool changed;
                ReconcileFindingKindEnum kind;
                AuditEventTypeEnum eventType;
                string description;
                if (container.State == ContainerStateEnum.Provisioning)
                {
                    if (present)
                    {
                        changed = await _Database.Containers.TransitionAsync(container.TenantId, container.Id, ContainerStateEnum.Provisioning, ContainerStateEnum.Active, token).ConfigureAwait(false);
                        kind = ReconcileFindingKindEnum.ProvisionCompleted;
                        eventType = AuditEventTypeEnum.ContainerProvisioned;
                        description = "container " + container.Name + " created (finished by the reconciler)";
                    }
                    else
                    {
                        changed = await _Database.Containers.DeleteInStateAsync(container.TenantId, container.Id, ContainerStateEnum.Provisioning, token).ConfigureAwait(false);
                        kind = ReconcileFindingKindEnum.ProvisionRolledBack;
                        eventType = AuditEventTypeEnum.ContainerProvisionFailed;
                        description = "container " + container.Name + " not created (rolled back by the reconciler)";
                    }
                }
                else
                {
                    if (present)
                    {
                        changed = await _Database.Containers.TransitionAsync(container.TenantId, container.Id, ContainerStateEnum.Deleting, ContainerStateEnum.Active, token).ConfigureAwait(false);
                        kind = ReconcileFindingKindEnum.DeleteRolledBack;
                        eventType = AuditEventTypeEnum.ReconcileFinding;
                        description = "container " + container.Name + " kept: an interrupted delete was rolled back by the reconciler";
                    }
                    else
                    {
                        OwnershipService? ownership = Ownership;
                        if (ownership != null) await ownership.RetireAsync(container, token).ConfigureAwait(false);
                        changed = await _Database.Containers.DeleteInStateAsync(container.TenantId, container.Id, ContainerStateEnum.Deleting, token).ConfigureAwait(false);
                        kind = ReconcileFindingKindEnum.DeleteCompleted;
                        eventType = AuditEventTypeEnum.ContainerDeleted;
                        description = "container " + container.Name + " deleted (finished by the reconciler)";
                    }
                }

                if (!changed) continue;
                if (_Namespace != null) await _Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
                ReconcileFinding finding = Finding(kind, container.BackendName, container);
                findings.Add(finding);
                WardenTelemetry.RecordReconcileFinding(kind.ToString());
                _Logging?.Info(_Header + kind + ": " + container.Id + " (" + container.BackendName + ")");
                await AuditAsync(eventType, container.TenantId, container.Id, description, token).ConfigureAwait(false);
            }
        }

        private async Task FindStandingAsync(List<ReconcileFinding> findings, CancellationToken token)
        {
            DateTime listedAt = _Clock();
            List<BackendContainer> backend;
            try
            {
                backend = await _Backend.ListAsync(_Options.BackendPrefix, token).ConfigureAwait(false);
            }
            catch (BackendUnavailableException ex)
            {
                _Logging?.Warn(_Header + "could not list backend containers, skipping orphan detection: " + ex.Message);
                return;
            }

            HashSet<string> present = new HashSet<string>(StringComparer.Ordinal);
            List<string> candidates = new List<string>();
            foreach (BackendContainer container in backend)
            {
                if (!ContainerNameRules.HasBackendPrefix(container.Name, _Options)) continue;
                present.Add(container.Name);
                if (!ContainerNameRules.IsReserved(container.Name, _Options)) candidates.Add(container.Name);
            }

            Dictionary<string, ReconcileFinding> standing = new Dictionary<string, ReconcileFinding>(StringComparer.Ordinal);
            HashSet<string> mapped = new HashSet<string>(StringComparer.Ordinal);
            for (int start = 0; start < candidates.Count; start += _Batch)
            {
                List<string> batch = candidates.GetRange(start, Math.Min(_Batch, candidates.Count - start));
                List<FrontendContainer> rows = await _Database.Containers.ReadByBackendNamesAsync(batch, token).ConfigureAwait(false);
                foreach (FrontendContainer row in rows) mapped.Add(row.BackendName);
            }

            foreach (string name in candidates)
            {
                if (mapped.Contains(name)) continue;
                standing[Key(ReconcileFindingKindEnum.Orphaned, name)] = Finding(ReconcileFindingKindEnum.Orphaned, name, null);
            }

            string? after = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                List<FrontendContainer> page = await _Database.Containers.ListPageAsync(after, 1000, token).ConfigureAwait(false);
                foreach (FrontendContainer row in page)
                {
                    if (row.State != ContainerStateEnum.Active) continue;
                    if (!ContainerNameRules.HasBackendPrefix(row.BackendName, _Options)) continue;
                    if (row.LastUpdateUtc >= listedAt) continue;
                    if (present.Contains(row.BackendName)) continue;
                    standing[Key(ReconcileFindingKindEnum.MissingBackend, row.BackendName)] = Finding(ReconcileFindingKindEnum.MissingBackend, row.BackendName, row);
                }

                if (page.Count < 1000) break;
                after = page[page.Count - 1].Id;
            }

            List<ReconcileFinding> fresh = new List<ReconcileFinding>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, ReconcileFinding> pair in standing)
                {
                    ReconcileFinding? known;
                    if (_Standing.TryGetValue(pair.Key, out known)) pair.Value.DetectedUtc = known.DetectedUtc;
                    else fresh.Add(pair.Value);
                }

                _Standing = standing;
            }

            findings.AddRange(standing.Values);
            foreach (ReconcileFinding finding in fresh)
            {
                WardenTelemetry.RecordReconcileFinding(finding.Kind.ToString());
                _Logging?.Warn(_Header + finding.Kind + ": " + finding.BackendName);
                string description = finding.Kind == ReconcileFindingKindEnum.Orphaned
                    ? "orphaned backend container " + finding.BackendName + " has no mapping (kept)"
                    : "container " + finding.Name + " is mapped but its backend container is missing";
                await AuditAsync(AuditEventTypeEnum.ReconcileFinding, finding.TenantId, finding.ContainerId, description, token).ConfigureAwait(false);
            }
        }

        private async Task ReportCountsAsync(CancellationToken token)
        {
            Dictionary<ContainerStateEnum, long> counts = await _Database.Containers.CountByStateAsync(token).ConfigureAwait(false);
            foreach (KeyValuePair<ContainerStateEnum, long> pair in counts) WardenTelemetry.SetContainerCount(pair.Key.ToString(), pair.Value);
        }

        private async Task AuditAsync(AuditEventTypeEnum eventType, string? tenantId, string? containerId, string description, CancellationToken token)
        {
            if (_Audit == null) return;
            AuditRecord record = AuditRecordFactory.System(eventType, tenantId, description);
            record.ResourceId = containerId;
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Container);
            await _Audit.RecordAsync(record, token).ConfigureAwait(false);
        }

        private ReconcileFinding Finding(ReconcileFindingKindEnum kind, string backendName, FrontendContainer? container)
        {
            ReconcileFinding finding = new ReconcileFinding();
            finding.Kind = kind;
            finding.BackendName = backendName;
            finding.TenantId = container?.TenantId;
            finding.ContainerId = container?.Id;
            finding.Name = container?.Name;
            finding.DetectedUtc = _Clock();
            return finding;
        }

        private static string Key(ReconcileFindingKindEnum kind, string backendName)
        {
            return kind + "|" + backendName;
        }

        private async Task LoopAsync(CancellationToken token)
        {
            TimeSpan delay = _InitialDelay;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                delay = TimeSpan.FromSeconds(_Options.ReconcileIntervalSeconds);
                Func<bool>? gate = ShouldRun;
                if (gate != null && !gate()) continue;
                try
                {
                    await RunOnceAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "pass failed, retrying in " + delay + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }
    }
}
