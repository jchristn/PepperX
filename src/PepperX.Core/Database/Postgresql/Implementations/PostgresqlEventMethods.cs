namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;

    /// <summary>
    /// PostgreSQL implementation of the event broadcast channel using <c>LISTEN</c>/<c>NOTIFY</c>. A listener
    /// holds one dedicated connection for as long as it listens. Thread-safe.
    /// </summary>
    public sealed class PostgresqlEventMethods : IEventMethods
    {
        #region Public-Members

        /// <summary>
        /// Maximum payload size in UTF-8 bytes. PostgreSQL rejects NOTIFY payloads of 8,000 bytes or more;
        /// this leaves headroom.
        /// </summary>
        public const int MaxPayloadBytes = 7900;

        #endregion

        #region Private-Members

        private static readonly TimeSpan _IdleCheck = TimeSpan.FromSeconds(15);
        private const int _IdleCheckTimeoutSeconds = 10;

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate event methods.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is null.</exception>
        public PostgresqlEventMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task PublishAsync(string channel, string payload, CancellationToken token = default)
        {
            ValidateChannel(channel);
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes)
                throw new ArgumentException("Event payload exceeds " + MaxPayloadBytes + " bytes.", nameof(payload));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pg_notify(@channel, @payload);"))
            {
                cmd.Parameters.AddWithValue("channel", channel);
                cmd.Parameters.AddWithValue("payload", payload);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task ListenAsync(string channel, Action<string> onPayload, Action? onListening, CancellationToken token = default)
        {
            ValidateChannel(channel);
            if (onPayload == null) throw new ArgumentNullException(nameof(onPayload));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                connection.Notification += (sender, args) =>
                {
                    if (String.Equals(args.Channel, channel, StringComparison.Ordinal)) onPayload(args.Payload);
                };

                // The channel is validated to letters, digits, and underscores, so it is safe to inline: LISTEN
                // takes an identifier, not a bind parameter.
                await using (NpgsqlCommand listen = new NpgsqlCommand("LISTEN " + channel + ";", connection))
                {
                    await listen.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                onListening?.Invoke();

                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (await connection.WaitAsync(_IdleCheck, token).ConfigureAwait(false)) continue;

                        // Nothing came for a while. A connection that a firewall or a lost server dropped without a word
                        // looks the same, so ask: the caller reconnects when this fails.
                        await using (NpgsqlCommand check = new NpgsqlCommand("SELECT 1;", connection))
                        {
                            check.CommandTimeout = _IdleCheckTimeoutSeconds;
                            await check.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Normal shutdown.
                }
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
