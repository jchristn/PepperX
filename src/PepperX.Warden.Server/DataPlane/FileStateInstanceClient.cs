namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Globalization;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using SyslogLogging;

    /// <summary>
    /// One file server of Warden as the nodes know it (FP9.8, FP10.6): it registers, renews its lease, and sends its operations on
    /// opens, locks, and share modes to the nodes, which decide them for the whole cluster. When the lease is lost, nothing it held
    /// counts any more: it registers again, and its host starts over. Thread-safe.
    /// </summary>
    internal sealed class FileStateInstanceClient : IAsyncDisposable
    {
        /// <summary>
        /// The longest a node is asked to wait for a change of a file's state, in milliseconds.
        /// </summary>
        public const int MaxWaitMs = 5000;

        /// <summary>
        /// The instance ID in use, or null before the first registration and after the lease was lost.
        /// </summary>
        public string? InstanceId
        {
            get
            {
                return Volatile.Read(ref _Registration)?.InstanceId;
            }
        }

        /// <summary>
        /// Calls refused because the nodes did not answer or the server is not registered.
        /// </summary>
        public long Unavailable
        {
            get
            {
                return Interlocked.Read(ref _Unavailable);
            }
        }

        private const string _Base = "/v1.0/fs/state/instances/";
        private const int _LostStatus = 412;
        private const int _NoRouteStatus = 404;
        private const int _TakenStatus = 409;
        private const int _FirstRefusal = 400;
        private const int _FirstFailure = 500;
        private const int _TooManyRequests = 429;
        private const int _ReadAttempts = 3;
        private const int _RenewalsPerLease = 4;
        private const int _DefaultLeaseSeconds = 15;
        private static readonly TimeSpan _Retry = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _OldNodeRetry = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan _ReleaseTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan _RemoveTimeout = TimeSpan.FromSeconds(5);
        private static readonly PepperXSerializer _Json = new PepperXSerializer();
        private readonly NfsNodeClient _Node;
        private readonly FileStateProtocolEnum _Protocol;
        private readonly IFileStateHost _Host;
        private readonly LoggingModule? _Logging;
        private readonly string _Header;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly SemaphoreSlim _Wake = new SemaphoreSlim(0, 1);
        private readonly TaskCompletionSource<bool> _First = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private FileStateInstance? _Registration = null;
        private Task _Run = Task.CompletedTask;
        private long _LeaseEndsMs = 0;
        private long _Unavailable = 0;
        private int _Disposed = 0;

        /// <summary>
        /// Instantiate. Nothing is sent before <see cref="Start"/>.
        /// </summary>
        /// <param name="node">Client of the nodes, for state calls alone.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="host">The file server.</param>
        /// <param name="logging">Logging, or null.</param>
        public FileStateInstanceClient(NfsNodeClient node, FileStateProtocolEnum protocol, IFileStateHost host, LoggingModule? logging)
        {
            _Node = node ?? throw new ArgumentNullException(nameof(node));
            _Host = host ?? throw new ArgumentNullException(nameof(host));
            _Protocol = protocol;
            _Logging = logging;
            _Header = "[FileState " + protocol + "] ";
        }

        /// <summary>
        /// Register in the background and stay registered.
        /// </summary>
        public void Start()
        {
            _Run = Task.Run(() => RunAsync(_Stop.Token));
        }

        /// <summary>
        /// Wait for the first registration.
        /// </summary>
        /// <param name="limit">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether the server is registered.</returns>
        /// <exception cref="Exception">The host could not start with the registration.</exception>
        public async Task<bool> WaitAsync(TimeSpan limit, CancellationToken token)
        {
            try
            {
                return await _First.Task.WaitAsync(limit, token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        /// <summary>
        /// Stop renewing.
        /// </summary>
        /// <param name="release">Release everything the server holds now. Otherwise it is kept until the lease ends, for clients to
        /// reclaim.</param>
        /// <returns>Task.</returns>
        public async Task StopAsync(bool release)
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await _Run.ConfigureAwait(false);
            FileStateInstance? held = Interlocked.Exchange(ref _Registration, null);
            if (release && held != null)
            {
                using (CancellationTokenSource limit = new CancellationTokenSource(_RemoveTimeout))
                {
                    try
                    {
                        await _Node.StateAsync(HttpMethod.Delete, _Base + held.InstanceId + "?protocol=" + _Protocol, null, held.Token, "state_remove", limit.Token, false).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // The lease ends by itself.
                    }
                }
            }

            _Stop.Dispose();
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await StopAsync(true).ConfigureAwait(false);
        }

        /// <summary>
        /// One operation on NFS state.
        /// </summary>
        /// <param name="request">Operation.</param>
        /// <param name="changes">Whether it changes state: it is then sent once, and not cancelled.</param>
        /// <param name="token">Cancellation token, for an operation that changes nothing.</param>
        /// <returns>The result, or null when there is none: a change may then have been made or not.</returns>
        /// <exception cref="FileStateDeniedException">The node refused the call for good, and changed nothing.</exception>
        public Task<FileNfsStateResult?> NfsAsync(FileNfsStateRequest request, bool changes, CancellationToken token)
        {
            return SendAsync<FileNfsStateResult>("nfs", request, "state_" + request.Operation.ToString().ToLowerInvariant(), changes, true, token);
        }

        /// <summary>
        /// One operation on the SMB state of a file.
        /// </summary>
        /// <param name="request">Operation.</param>
        /// <param name="changes">Whether it changes state: it is then sent once, and not cancelled.</param>
        /// <param name="token">Cancellation token, for an operation that changes nothing.</param>
        /// <returns>The result, or null when there is none: a change may then have been made or not.</returns>
        /// <exception cref="FileStateDeniedException">The node refused the call for good, and changed nothing.</exception>
        public Task<FileSmbStateResult?> SmbAsync(FileSmbStateRequest request, bool changes, CancellationToken token)
        {
            // A wait is as long as nothing happens.
            return SendAsync<FileSmbStateResult>("smb", request, "state_" + request.Operation.ToString().ToLowerInvariant(), changes, request.Operation != FileSmbStateOperationEnum.Wait, token);
        }

        /// <summary>
        /// Carry out what administrators order this instance to release (archive/FILE_PROTOCOLS_PLAN.md FP16.6), until cancelled.
        /// </summary>
        /// <param name="release">Releases one open or lock; its answer is null when it is let go of, else why not.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunReleasesAsync(Func<FileHoldOrder, Task<string?>> release, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(release);
            while (!token.IsCancellationRequested)
            {
                TimeSpan pause = _Retry;
                try
                {
                    FileStateInstance? held = Volatile.Read(ref _Registration);
                    if (held != null)
                    {
                        string path = _Base + held.InstanceId + "/releases?protocol=" + _Protocol;
                        NodeAnswer answer = await _Node.StateAsync(HttpMethod.Get, path + "&waitMs=" + MaxWaitMs.ToString(CultureInfo.InvariantCulture), null, held.Token, "state_releases", token, false).ConfigureAwait(false);
                        if (answer.Status >= 200 && answer.Status < 300 && answer.Bytes != null)
                        {
                            pause = TimeSpan.Zero;
                            foreach (FileHoldOrder order in _Json.DeserializeJson<FileHoldOrderList>(answer.Bytes).Orders)
                            {
                                string? failure = await TryReleaseAsync(release, order).ConfigureAwait(false);
                                _Logging?.Warn(_Header + "administrator's order to release " + order.Kind + " " + order.HoldId + ": " + (failure ?? "released"));
                                // Without an answer the order comes again, and finds nothing left to release.
                                await _Node.StateAsync(HttpMethod.Post, path, new FileHoldOrderAnswer { OrderId = order.OrderId, Released = failure == null, Message = failure }, held.Token, "state_release_answer", CancellationToken.None).ConfigureAwait(false);
                            }
                        }
                        else if (answer.Status == _NoRouteStatus)
                        {
                            // A node of an earlier version, during an upgrade.
                            pause = _OldNodeRetry;
                        }
                    }

                    if (pause > TimeSpan.Zero) await Task.Delay(pause, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _Logging?.Warn(_Header + "reading the orders to release locks and opens failed: " + ex.GetType().Name + ": " + ex.Message);
                    await Task.Delay(_Retry, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        private static async Task<string?> TryReleaseAsync(Func<FileHoldOrder, Task<string?>> release, FileHoldOrder order)
        {
            try
            {
                // A close waits for the request that runs on the file.
                return await release(order).WaitAsync(_ReleaseTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return "A request of the client still runs on the file. Try again.";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return ex.GetType().Name + ": " + ex.Message;
            }
        }

        private async Task<T?> SendAsync<T>(string route, object request, string operation, bool changes, bool timed, CancellationToken token) where T : class
        {
            FileStateInstance? held = Volatile.Read(ref _Registration);
            // A node may believe for a moment longer that the lease runs; what was held may be another's by then.
            if (held == null || Environment.TickCount64 > Volatile.Read(ref _LeaseEndsMs))
            {
                Interlocked.Increment(ref _Unavailable);
                return null;
            }

            NodeAnswer answer = new NodeAnswer();
            for (int attempt = 0; attempt < (changes ? 1 : _ReadAttempts); attempt++)
            {
                // The second attempt goes to the next node when the first one's connection broke.
                answer = await _Node.StateAsync(HttpMethod.Post, _Base + held.InstanceId + "/" + route, request, held.Token, operation, changes ? CancellationToken.None : token, timed).ConfigureAwait(false);
                if (answer.Status != 0) break;
            }

            if (answer.Status >= 200 && answer.Status < 300 && answer.Bytes != null && answer.Bytes.Length > 0)
            {
                try
                {
                    return _Json.DeserializeJson<T>(answer.Bytes);
                }
                catch (JsonException ex)
                {
                    _Logging?.Warn(_Header + operation + ": a node's answer could not be read: " + ex.Message);
                }
            }
            else if (answer.Status == _LostStatus)
            {
                Lose(held);
            }
            else if (answer.Status >= _FirstRefusal && answer.Status < _FirstFailure && answer.Status != _TooManyRequests)
            {
                throw new FileStateDeniedException(operation + " refused (" + answer.Status.ToString(CultureInfo.InvariantCulture) + " " + answer.Error + "): " + answer.Message);
            }
            else if (answer.Status != 0)
            {
                _Logging?.Warn(_Header + operation + " refused (" + answer.Status.ToString(CultureInfo.InvariantCulture) + " " + answer.Error + "): " + answer.Message);
            }

            Interlocked.Increment(ref _Unavailable);
            return null;
        }

        private void Lose(FileStateInstance held)
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _Registration, null, held), held)) return;
            _Logging?.Warn(_Header + "instance " + held.InstanceId + " lost its lease on the nodes; opens and locks of its clients no longer count");
            Signal();
        }

        private void Signal()
        {
            try
            {
                _Wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already awake.
            }
        }

        private async Task RunAsync(CancellationToken token)
        {
            bool again = false;
            bool warned = false;
            string? refused = null;
            FileStateIdentity? identity = null;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    FileStateInstance? held = Volatile.Read(ref _Registration);
                    if (held != null)
                    {
                        int lease = held.LeaseSeconds > 0 ? held.LeaseSeconds : _DefaultLeaseSeconds;
                        await _Wake.WaitAsync(TimeSpan.FromSeconds((double)lease / _RenewalsPerLease), token).ConfigureAwait(false);
                        while (Volatile.Read(ref _Registration) != null)
                        {
                            long asked = Environment.TickCount64;
                            NodeAnswer renewed = await _Node.StateAsync(HttpMethod.Post, _Base + held.InstanceId + "/renew?protocol=" + _Protocol, null, held.Token, "state_renew", token, false).ConfigureAwait(false);
                            if (renewed.Status >= 200 && renewed.Status < 300)
                            {
                                Volatile.Write(ref _LeaseEndsMs, asked + ((long)lease * 1000));
                                break;
                            }

                            if (renewed.Status == _LostStatus) Lose(held);
                            else await Task.Delay(_Retry, token).ConfigureAwait(false);
                        }

                        continue;
                    }

                    // A lost registration asks for the identity again: its name may be another server's by now.
                    identity ??= await _Host.IdentifyAsync(refused, token).ConfigureAwait(false);
                    refused = null;
                    long sent = Environment.TickCount64;
                    NodeAnswer answer = await _Node.StateAsync(HttpMethod.Put, _Base + identity.InstanceId, new FileStateInstanceRequest { Protocol = _Protocol, Secret = identity.Secret }, null, "state_register", token, false).ConfigureAwait(false);
                    if (answer.Status == _TakenStatus)
                    {
                        _Logging?.Warn(_Header + "the nodes have another server named " + identity.InstanceId + "; registering under a new name");
                        refused = identity.InstanceId;
                        identity = null;
                        continue;
                    }

                    if (answer.Status < 200 || answer.Status >= 300 || answer.Bytes == null)
                    {
                        if (!warned) _Logging?.Warn(_Header + "not registered with the nodes, so opens and locks are refused or delayed: " + (answer.Message ?? "status " + answer.Status.ToString(CultureInfo.InvariantCulture)));
                        warned = true;
                        await Task.Delay(_Retry, token).ConfigureAwait(false);
                        continue;
                    }

                    FileStateInstance instance = _Json.DeserializeJson<FileStateInstance>(answer.Bytes);
                    await _Host.RegisteredAsync(instance, again, token).ConfigureAwait(false);
                    Volatile.Write(ref _LeaseEndsMs, sent + ((long)(instance.LeaseSeconds > 0 ? instance.LeaseSeconds : _DefaultLeaseSeconds) * 1000));
                    Volatile.Write(ref _Registration, instance);
                    _Logging?.Info(_Header + "registered as " + instance.InstanceId + " (lease " + instance.LeaseSeconds.ToString(CultureInfo.InvariantCulture) + " s"
                        + (instance.Restarted ? ", clients may reclaim for " + instance.GraceSeconds.ToString(CultureInfo.InvariantCulture) + " s)" : ")"));
                    try
                    {
                        await _Host.ReadyAsync(again, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && !_First.Task.IsCompleted)
                    {
                        // The listener cannot start, such as when its port is taken: the caller that waits for it reports that.
                        _First.TrySetException(ex);
                        return;
                    }

                    identity = null;
                    again = true;
                    warned = false;
                    _First.TrySetResult(true);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _Logging?.Warn(_Header + "keeping the registration failed: " + ex.GetType().Name + ": " + ex.Message);
                    try
                    {
                        await Task.Delay(_Retry, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            _First.TrySetResult(false);
        }
    }
}
