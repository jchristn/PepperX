namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Concurrent;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Jobs;
    using SyslogLogging;

    /// <summary>
    /// Passes <c>SCRIPT FLUSH</c> and <c>SCRIPT KILL</c> between the nodes of a cluster. A node that misses a flush notices it when
    /// it next reports to the script store.
    /// </summary>
    internal sealed class ScriptCluster : IDisposable
    {
        #region Internal-Members

        /// <summary>Drops the compiled scripts of a scope.</summary>
        internal Action<string>? Flushed { get; set; } = null;

        /// <summary>Stops the scripts of this node: scope, container, and whether to stop functions.</summary>
        internal Func<string, string, bool, ScriptKillResultEnum>? Kill { get; set; } = null;

        /// <summary>
        /// Longest wait for the other nodes' answers to a kill. Default: 1 second. Minimum: 1 millisecond.
        /// </summary>
        internal TimeSpan KillTimeout
        {
            get
            {
                return _KillTimeout;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromMilliseconds(1), nameof(KillTimeout));
                _KillTimeout = value;
            }
        }

        #endregion

        #region Internal-Members

        internal LivenessRegistry? Liveness { get; set; } = null;

        #endregion

        #region Private-Members

        private const string _Header = "[ScriptCluster] ";
        private const string _Channel = "pepperx_scripts";
        private const int _DefaultDeadAfterSeconds = 30;

        private readonly IEventMethods _Events;
        private readonly INodeMethods _Nodes;
        private readonly string _NodeId;
        private readonly int _DeadAfterSeconds;
        private readonly LoggingModule? _Logging;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, ScriptKillRound> _Rounds = new ConcurrentDictionary<string, ScriptKillRound>(StringComparer.Ordinal);
        private TimeSpan _KillTimeout = TimeSpan.FromSeconds(1);
        private int _Started = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="events">Messages between nodes.</param>
        /// <param name="nodes">The nodes.</param>
        /// <param name="nodeId">This node.</param>
        /// <param name="logging">Log, or null.</param>
        /// <param name="heartbeatIntervalSeconds">How often a node reports that it is alive. A node that has missed several reports is not waited for.</param>
        internal ScriptCluster(IEventMethods events, INodeMethods nodes, string nodeId, LoggingModule? logging, int heartbeatIntervalSeconds)
        {
            _Events = events ?? throw new ArgumentNullException(nameof(events));
            _Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            _NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            _Logging = logging;
            _DeadAfterSeconds = Math.Max(_DefaultDeadAfterSeconds, heartbeatIntervalSeconds * 3);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Cts.Cancel();
            _Cts.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Start to listen. Further calls do nothing.
        /// </summary>
        internal void Start()
        {
            if (Interlocked.Exchange(ref _Started, 1) == 0) _ = Task.Run(() => ListenAsync(_Cts.Token));
        }

        /// <summary>
        /// Tell the other nodes that a scope's scripts are gone.
        /// </summary>
        /// <param name="scope">Scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal Task SendFlushAsync(string scope, CancellationToken token)
        {
            return SendAsync(new ScriptClusterMessage { Kind = ScriptClusterMessage.Flush, Scope = scope }, token);
        }

        /// <summary>
        /// Stop scripts on the other nodes, and wait a short time for their answers.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="containerId">Container.</param>
        /// <param name="functions">Whether to stop functions instead of scripts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The most important answer.</returns>
        internal async Task<ScriptKillResultEnum> KillAsync(string scope, string containerId, bool functions, CancellationToken token)
        {
            int others = Math.Max(0, (await _Nodes.ListAsync(token).ConfigureAwait(false)).Count - (await _Nodes.ListDeadAsync(_DeadAfterSeconds, token).ConfigureAwait(false)).Count - 1);
            if (others == 0) return ScriptKillResultEnum.None;

            string id = Guid.NewGuid().ToString("N");
            ScriptKillRound round = new ScriptKillRound(others);
            _Rounds[id] = round;
            try
            {
                await SendAsync(new ScriptClusterMessage { Kind = ScriptClusterMessage.Kill, Id = id, Scope = scope, ContainerId = containerId, Functions = functions }, token).ConfigureAwait(false);
                try
                {
                    await round.Done.WaitAsync(_KillTimeout, token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // A node is gone or slow. Answer with what the others said.
                }
                return round.Result;
            }
            finally
            {
                _Rounds.TryRemove(id, out ScriptKillRound? _);
            }
        }

        #endregion

        #region Private-Methods

        private Task SendAsync(ScriptClusterMessage message, CancellationToken token)
        {
            message.NodeId = _NodeId;
            return _Events.PublishAsync(_Channel, JsonSerializer.Serialize(message), token);
        }

        private async Task ListenAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("scripts.listener", "Receives script loads, flushes, and kills from other controllers.");
            int backoffMs = 250;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Events.ListenAsync(_Channel, Receive, () =>
                    {
                        backoffMs = 250;
                        live?.Tick();
                    }, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    live?.Fail(e.Message);
                    _Logging?.Warn(_Header + "listener disconnected: " + e.Message + "; reconnecting");
                }

                try
                {
                    await Task.Delay(backoffMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                backoffMs = Math.Min(backoffMs * 2, 10000);
            }
        }

        private void Receive(string payload)
        {
            try
            {
                ScriptClusterMessage? message = JsonSerializer.Deserialize<ScriptClusterMessage>(payload);
                if (message == null || String.Equals(message.NodeId, _NodeId, StringComparison.Ordinal)) return;
                switch (message.Kind)
                {
                    case ScriptClusterMessage.Flush:
                        Flushed?.Invoke(message.Scope);
                        break;
                    case ScriptClusterMessage.Kill:
                        _ = Task.Run(() => AnswerAsync(message));
                        break;
                    case ScriptClusterMessage.Answer:
                        if (_Rounds.TryGetValue(message.Id, out ScriptKillRound? round)) round.Add(message.Result);
                        break;
                    default:
                        break;
                }
            }
            catch (JsonException e)
            {
                _Logging?.Warn(_Header + "unreadable message: " + e.Message);
            }
        }

        private async Task AnswerAsync(ScriptClusterMessage question)
        {
            try
            {
                ScriptKillResultEnum result = Kill == null ? ScriptKillResultEnum.None : Kill(question.Scope, question.ContainerId, question.Functions);
                await SendAsync(new ScriptClusterMessage { Kind = ScriptClusterMessage.Answer, Id = question.Id, Result = result }, _Cts.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "could not answer a kill: " + e.Message);
            }
        }

        #endregion
    }
}
