namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Telemetry;
    using Switchboard.Core;
    using Switchboard.Core.Models.Analytics;
    using SyslogLogging;

    /// <summary>
    /// The single path into request history (W6.4): a bounded, fire-and-forget write queue with one writer task.
    /// <see cref="Enqueue"/> never blocks and never throws; when the queue is full, or a write fails, the entry is
    /// dropped and counted (<see cref="Dropped"/> and <c>warden_history_dropped_total</c>). Before queuing, every entry
    /// has its headers and URL redacted, data-plane bodies removed unless
    /// <see cref="RequestHistoryOptions.CaptureDataPlaneBodies"/> is set, and bodies cut to
    /// <see cref="RequestHistoryOptions.MaxBodyBytes"/>. Sources: the management server's PostRouting hook, and (from
    /// W14) Switchboard's <c>RequestCompleted</c> and <c>TcpSessionCompleted</c> callbacks through
    /// <see cref="RecordRequestCompleted"/> and <see cref="RecordTcpSessionCompleted"/>. Audit events never come through
    /// here. Thread-safe.
    /// </summary>
    public sealed class RequestHistoryRecorder : IAsyncDisposable, IDisposable
    {
        /// <summary>
        /// Entries accepted into the queue.
        /// </summary>
        public long Enqueued
        {
            get
            {
                return Interlocked.Read(ref _Enqueued);
            }
        }

        /// <summary>
        /// Entries written to the store.
        /// </summary>
        public long Written
        {
            get
            {
                return Interlocked.Read(ref _Written);
            }
        }

        /// <summary>
        /// Entries dropped: queue full, recorder stopped, or the write failed.
        /// </summary>
        public long Dropped
        {
            get
            {
                return Interlocked.Read(ref _Dropped);
            }
        }

        /// <summary>
        /// Entries waiting in the queue.
        /// </summary>
        public int Pending
        {
            get
            {
                return _Queue.Reader.CanCount ? _Queue.Reader.Count : 0;
            }
        }

        /// <summary>
        /// The options. Never null.
        /// </summary>
        public RequestHistoryOptions Options { get; }

        private const string _Header = "[RequestHistoryRecorder] ";
        private readonly IRequestHistoryMethods _Store;
        private readonly LoggingModule? _Logging;
        private readonly Channel<RequestHistoryEntry> _Queue;
        private readonly object _Lock = new object();
        private CancellationTokenSource? _Cancel = null;
        private Task? _Worker = null;
        private long _Enqueued = 0;
        private long _Written = 0;
        private long _Dropped = 0;
        private bool _Stopped = false;

        /// <summary>
        /// Instantiate. Entries queue up until <see cref="Start"/> is called.
        /// </summary>
        /// <param name="store">Request history store.</param>
        /// <param name="options">Options; null for the defaults.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
        public RequestHistoryRecorder(IRequestHistoryMethods store, RequestHistoryOptions? options = null, LoggingModule? logging = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            Options = options ?? new RequestHistoryOptions();
            _Logging = logging;
            BoundedChannelOptions channel = new BoundedChannelOptions(Options.QueueCapacity);
            channel.FullMode = BoundedChannelFullMode.Wait;
            channel.SingleReader = true;
            channel.SingleWriter = false;
            _Queue = Channel.CreateBounded<RequestHistoryEntry>(channel);
        }

        /// <summary>
        /// Start the writer task. Calling it again does nothing.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The recorder was stopped.</exception>
        public void Start()
        {
            lock (_Lock)
            {
                ObjectDisposedException.ThrowIf(_Stopped, this);
                if (_Worker != null) return;
                _Cancel = new CancellationTokenSource();
                CancellationToken token = _Cancel.Token;
                _Worker = Task.Run(() => RunAsync(token));
            }
        }

        /// <summary>
        /// Queue an entry. Never blocks and never throws.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>True when queued; false when recording is disabled, the entry was not sampled, or it was dropped.</returns>
        public bool Enqueue(RequestHistoryEntry? entry)
        {
            if (entry == null || !Options.Enabled) return false;
            if (entry.Protocol != ProtocolEnum.Management && !Sampled()) return false;
            try
            {
                Prepare(entry);
            }
            catch (Exception ex)
            {
                Drop("could not prepare entry: " + ex.GetType().Name);
                return false;
            }

            if (_Stopped || !_Queue.Writer.TryWrite(entry))
            {
                Drop(null);
                return false;
            }

            Interlocked.Increment(ref _Enqueued);
            return true;
        }

        /// <summary>
        /// Record a proxied HTTP request from Switchboard's <c>Callbacks.RequestCompleted</c> summary (called by the W14
        /// host). Tenant, principal, and frontend path come from the decision state when it implements
        /// <see cref="IRequestHistoryState"/>. Summaries carry no headers, bodies, or query strings.
        /// </summary>
        /// <param name="summary">Summary.</param>
        /// <param name="protocol">Data plane the listener serves (REST, S3, WebSocket, MCP over HTTP).</param>
        /// <returns>True when queued. A health or readiness probe on the REST port is not queued (and not counted as a
        /// drop) unless <see cref="RequestHistoryOptions.CaptureHealthChecks"/> is set.</returns>
        public bool RecordRequestCompleted(GatewayRequestSummary? summary, ProtocolEnum protocol)
        {
            if (summary == null || !Options.Enabled) return false;
            if (IsSkippedProbe(summary, protocol)) return false;
            try
            {
                IRequestHistoryState? state = summary.State as IRequestHistoryState;
                RequestHistoryEntry entry = new RequestHistoryEntry();
                entry.Protocol = protocol;
                entry.TenantId = state?.TenantId;
                entry.UserId = state?.UserId;
                entry.PrincipalName = state?.PrincipalName;
                entry.Method = summary.Method;
                entry.Path = state?.FrontendPath ?? summary.Path;
                entry.Url = entry.Path;
                entry.StatusCode = summary.StatusCode;
                entry.DurationMs = summary.DurationMs;
                entry.SourceIp = summary.ClientIp;
                entry.RequestBodyBytes = summary.BytesIn;
                entry.ResponseBodyBytes = summary.BytesOut;
                entry.CreatedUtc = summary.StartedUtc;
                entry.CompletedUtc = summary.StartedUtc.AddMilliseconds(summary.DurationMs);
                return Enqueue(entry);
            }
            catch (Exception ex)
            {
                Drop("could not map request summary: " + ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// Whether a proxied request is a health or readiness probe that is not recorded. Only the REST port answers the
        /// probes; on the other HTTP ports the same path is tenant traffic (an S3 bucket named <c>v1.0</c>, say).
        /// </summary>
        /// <param name="summary">Summary.</param>
        /// <param name="protocol">Data plane the listener serves.</param>
        /// <returns>True when the request is skipped.</returns>
        public bool IsSkippedProbe(GatewayRequestSummary summary, ProtocolEnum protocol)
        {
            ArgumentNullException.ThrowIfNull(summary);
            if (Options.CaptureHealthChecks || protocol != ProtocolEnum.Rest) return false;
            return HealthProbePaths.IsProbe(summary.Path);
        }

        /// <summary>
        /// Record a RESP or MCP over TCP connection from Switchboard's <c>Callbacks.TcpSessionCompleted</c> summary (called
        /// by the W14 host): one entry per connection, with commands and denials from the handler state when it
        /// implements <see cref="IRequestHistoryState"/>, client-side byte counts, and a status mapped from the outcome
        /// (clean or drained 200, rejected 403, dial failure 502, reset or timeout 504, handler error 500).
        /// </summary>
        /// <param name="summary">Summary.</param>
        /// <param name="protocol">Data plane (RESP or MCP over TCP).</param>
        /// <returns>True when queued.</returns>
        public bool RecordTcpSessionCompleted(TcpSessionSummary? summary, ProtocolEnum protocol)
        {
            if (summary == null || !Options.Enabled) return false;
            try
            {
                IRequestHistoryState? state = summary.State as IRequestHistoryState;
                RequestHistoryEntry entry = new RequestHistoryEntry();
                entry.Protocol = protocol;
                entry.TenantId = state?.TenantId;
                entry.UserId = state?.UserId;
                entry.PrincipalName = state?.PrincipalName;
                entry.Method = RequestHistoryEntry.SessionMethod;
                entry.Path = state?.FrontendPath ?? ("/" + protocol.ToString().ToLowerInvariant());
                entry.Url = entry.Path;
                entry.StatusCode = StatusOf(summary);
                entry.DurationMs = summary.DurationMs;
                entry.SourceIp = summary.ClientAddress;
                entry.RequestBodyBytes = summary.BytesFromClient;
                entry.ResponseBodyBytes = summary.BytesToClient;
                entry.SessionCommands = state?.Commands ?? 0;
                entry.SessionDenials = state?.Denials ?? 0;
                entry.ResponseHeaders["x-warden-close-reason"] = summary.CloseReason.ToString();
                entry.CreatedUtc = summary.ConnectedUtc;
                entry.CompletedUtc = summary.ClosedUtc;
                return Enqueue(entry);
            }
            catch (Exception ex)
            {
                Drop("could not map TCP session summary: " + ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// Stop accepting entries, write what is queued (until <paramref name="drainTimeout"/>), and stop the writer.
        /// Entries left in the queue at the deadline are counted as dropped.
        /// </summary>
        /// <param name="drainTimeout">How long to keep writing queued entries.</param>
        /// <param name="token">Cancellation token; cancelling it stops the drain at once.</param>
        /// <returns>A task.</returns>
        public async Task StopAsync(TimeSpan drainTimeout, CancellationToken token = default)
        {
            Task? worker;
            CancellationTokenSource? cancel;
            lock (_Lock)
            {
                if (_Stopped) return;
                _Stopped = true;
                _Queue.Writer.TryComplete();
                worker = _Worker;
                cancel = _Cancel;
            }

            if (worker != null)
            {
                try
                {
                    await worker.WaitAsync(drainTimeout, token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
                catch (OperationCanceledException)
                {
                }

                cancel?.Cancel();
                try
                {
                    await worker.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            while (_Queue.Reader.TryRead(out RequestHistoryEntry? _)) Drop(null);
            cancel?.Dispose();
        }

        /// <summary>
        /// Stop, draining for up to two seconds.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            await StopAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Stop without draining; queued entries are dropped.
        /// </summary>
        public void Dispose()
        {
            StopAsync(TimeSpan.Zero, CancellationToken.None).GetAwaiter().GetResult();
        }

        private async Task RunAsync(CancellationToken token)
        {
            try
            {
                while (await _Queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_Queue.Reader.TryRead(out RequestHistoryEntry? entry))
                    {
                        try
                        {
                            await _Store.CreateAsync(entry, token).ConfigureAwait(false);
                            Interlocked.Increment(ref _Written);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            Drop(null);
                            return;
                        }
                        catch (Exception ex)
                        {
                            Drop("write failed: " + ex.GetType().Name + ": " + ex.Message);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void Prepare(RequestHistoryEntry entry)
        {
            entry.RequestHeaders = RequestHistoryRedactor.Redact(entry.RequestHeaders);
            entry.ResponseHeaders = RequestHistoryRedactor.Redact(entry.ResponseHeaders);
            entry.Url = RequestHistoryRedactor.RedactUrl(entry.Url);
            if (entry.Protocol != ProtocolEnum.Management && !Options.CaptureDataPlaneBodies)
            {
                if (entry.RequestBody != null && entry.RequestBodyBytes == 0) entry.RequestBodyBytes = Encoding.UTF8.GetByteCount(entry.RequestBody);
                if (entry.ResponseBody != null && entry.ResponseBodyBytes == 0) entry.ResponseBodyBytes = Encoding.UTF8.GetByteCount(entry.ResponseBody);
                entry.RequestBody = null;
                entry.ResponseBody = null;
                entry.RequestBodyTruncated = false;
                entry.ResponseBodyTruncated = false;
                return;
            }

            int max = Options.MaxBodyBytes;
            if (entry.RequestBody != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(entry.RequestBody);
                if (entry.RequestBodyBytes < bytes.Length) entry.RequestBodyBytes = bytes.Length;
                if (bytes.Length > max)
                {
                    entry.RequestBody = Encoding.UTF8.GetString(bytes, 0, max);
                    entry.RequestBodyTruncated = true;
                }
            }

            if (entry.ResponseBody != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(entry.ResponseBody);
                if (entry.ResponseBodyBytes < bytes.Length) entry.ResponseBodyBytes = bytes.Length;
                if (bytes.Length > max)
                {
                    entry.ResponseBody = Encoding.UTF8.GetString(bytes, 0, max);
                    entry.ResponseBodyTruncated = true;
                }
            }
        }

        private bool Sampled()
        {
            double rate = Options.DataPlaneSampleRate;
            if (rate >= 1.0) return true;
            if (rate <= 0.0) return false;
            return Random.Shared.NextDouble() < rate;
        }

        private void Drop(string? reason)
        {
            Interlocked.Increment(ref _Dropped);
            WardenTelemetry.RecordHistoryDropped();
            if (reason != null) _Logging?.Debug(_Header + "dropped an entry: " + reason);
        }

        private static int StatusOf(TcpSessionSummary summary)
        {
            if (summary.CloseReason == TcpCloseReasonEnum.HandlerError) return 500;
            switch (summary.Outcome)
            {
                case TcpOutcomeEnum.Rejected:
                    return 403;
                case TcpOutcomeEnum.DialFailure:
                    return 502;
                case TcpOutcomeEnum.ResetOrTimeout:
                    return 504;
                default:
                    return 200;
            }
        }
    }
}
