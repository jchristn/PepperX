namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One channel subscription on its own connection, reconnecting with backoff (1 s doubling to 10 s). Messages sent
    /// while disconnected are lost, so the owner's reconnect callback runs after each reconnection. Thread-safe.
    /// </summary>
    public sealed class RespSubscription : IDisposable
    {
        private readonly string _Host;
        private readonly int _Port;
        private readonly string _Channel;
        private readonly Action<string> _OnMessage;
        private readonly Action? _OnReconnect;
        private readonly CancellationTokenSource _Cancel;
        private Task? _Loop = null;

        /// <summary>
        /// Instantiate; call <see cref="Start"/>.
        /// </summary>
        /// <param name="host">Host.</param>
        /// <param name="port">Port.</param>
        /// <param name="channel">Channel.</param>
        /// <param name="onMessage">Message callback.</param>
        /// <param name="onReconnect">Reconnect callback, or null.</param>
        /// <param name="stopping">Cancelled when the store stops.</param>
        public RespSubscription(string host, int port, string channel, Action<string> onMessage, Action? onReconnect, CancellationToken stopping)
        {
            _Host = host;
            _Port = port;
            _Channel = channel;
            _OnMessage = onMessage;
            _OnReconnect = onReconnect;
            _Cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        }

        /// <summary>
        /// Whether the subscription is connected and subscribed.
        /// </summary>
        public bool Connected { get; private set; } = false;

        /// <summary>
        /// Start the loop.
        /// </summary>
        public void Start()
        {
            _Loop = Task.Run(() => LoopAsync(_Cancel.Token));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Cancel.IsCancellationRequested) return;
            _Cancel.Cancel();
        }

        private async Task LoopAsync(CancellationToken token)
        {
            TimeSpan backoff = TimeSpan.FromSeconds(1);
            bool everConnected = false;
            while (!token.IsCancellationRequested)
            {
                RespConnection? connection = null;
                try
                {
                    connection = await RespConnection.ConnectAsync(_Host, _Port, null, token).ConfigureAwait(false);
                    using (token.Register(() => connection.Dispose()))
                    {
                        await connection.WriteAsync(new List<string[]> { new string[] { "SUBSCRIBE", _Channel } }, token).ConfigureAwait(false);
                        CommandReply confirm = await connection.ReadAsync(token).ConfigureAwait(false);
                        if (confirm.IsError) throw new SharedStoreException("SUBSCRIBE failed: " + RespConnection.Text(confirm));
                        Connected = true;
                        backoff = TimeSpan.FromSeconds(1);
                        if (everConnected) Invoke(_OnReconnect);
                        everConnected = true;
                        while (!token.IsCancellationRequested)
                        {
                            CommandReply reply = await connection.ReadAsync(token).ConfigureAwait(false);
                            IReadOnlyList<CommandReply>? items = reply.Items;
                            if (items == null || items.Count < 3) continue;
                            if (!String.Equals(RespConnection.Text(items[0]), "message", StringComparison.OrdinalIgnoreCase)) continue;
                            string? payload = RespConnection.Text(items[2]);
                            if (payload != null)
                            {
                                try
                                {
                                    _OnMessage(payload);
                                }
                                catch (Exception)
                                {
                                }
                            }
                        }
                    }
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                }
                catch (Exception)
                {
                    return;
                }
                finally
                {
                    Connected = false;
                    connection?.Dispose();
                }

                try
                {
                    await Task.Delay(backoff, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                backoff = TimeSpan.FromSeconds(Math.Min(10, backoff.TotalSeconds * 2));
            }
        }

        private static void Invoke(Action? action)
        {
            if (action == null) return;
            try
            {
                action();
            }
            catch (Exception)
            {
            }
        }
    }
}
