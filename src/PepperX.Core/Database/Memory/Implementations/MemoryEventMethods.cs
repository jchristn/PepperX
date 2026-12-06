namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;

    /// <summary>
    /// Memory-mode event channels: in-process fan-out to every listener of a channel, with the PostgreSQL
    /// implementation's channel and payload validation. Nothing crosses the process (a Memory node is
    /// standalone).
    /// </summary>
    public sealed class MemoryEventMethods : IEventMethods
    {
        #region Public-Members

        /// <summary>
        /// Largest payload accepted, in UTF-8 bytes (the same limit as PostgreSQL NOTIFY).
        /// </summary>
        public static int MaxPayloadBytes
        {
            get
            {
                return _MaxPayloadBytes;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _MaxPayloadBytes = 7900;
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<long, Action<string>>> _Listeners = new ConcurrentDictionary<string, ConcurrentDictionary<long, Action<string>>>(StringComparer.Ordinal);
        private long _NextListener = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the channels.
        /// </summary>
        public MemoryEventMethods()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Deliver a payload to every current listener of a channel. A listener that throws does not stop
        /// delivery to the others.
        /// </summary>
        /// <param name="channel">Channel (letters, digits, and underscores).</param>
        /// <param name="payload">Payload.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task PublishAsync(string channel, string payload, CancellationToken token = default)
        {
            ValidateChannel(channel);
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (Encoding.UTF8.GetByteCount(payload) > _MaxPayloadBytes)
                throw new ArgumentException("Event payload exceeds " + _MaxPayloadBytes + " bytes.", nameof(payload));

            ConcurrentDictionary<long, Action<string>>? listeners;
            if (_Listeners.TryGetValue(channel, out listeners))
            {
                foreach (KeyValuePair<long, Action<string>> listener in listeners)
                {
                    try
                    {
                        listener.Value(payload);
                    }
                    catch (Exception)
                    {
                        // One failing listener must not break delivery to the rest.
                    }
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Listen on a channel until the token is cancelled.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="onPayload">Callback per payload.</param>
        /// <param name="onListening">Callback once listening.</param>
        /// <param name="token">Cancellation token; cancel to stop listening.</param>
        /// <returns>A task that completes when listening stops.</returns>
        public async Task ListenAsync(string channel, Action<string> onPayload, Action? onListening, CancellationToken token = default)
        {
            ValidateChannel(channel);
            if (onPayload == null) throw new ArgumentNullException(nameof(onPayload));

            long id = Interlocked.Increment(ref _NextListener);
            ConcurrentDictionary<long, Action<string>> listeners = _Listeners.GetOrAdd(channel, _ => new ConcurrentDictionary<long, Action<string>>());
            listeners[id] = onPayload;
            try
            {
                onListening?.Invoke();
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Normal shutdown.
            }
            finally
            {
                Action<string>? removed;
                listeners.TryRemove(id, out removed);
            }
        }

        #endregion

        #region Private-Methods

        private static void ValidateChannel(string channel)
        {
            if (String.IsNullOrEmpty(channel)) throw new ArgumentNullException(nameof(channel));
            foreach (char c in channel)
            {
                if (!(Char.IsLetterOrDigit(c) || c == '_')) throw new ArgumentException("Channel may contain only letters, digits, and underscores.", nameof(channel));
            }
        }

        #endregion
    }
}
