namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;

    /// <summary>
    /// One RESP connection to a PepperX node, for Warden's shared state (W14.4). Pipelines commands and reads replies
    /// with <see cref="RespReplyReader"/>. Not thread-safe: the owner serializes use.
    /// </summary>
    public sealed class RespConnection : IDisposable
    {
        private const int _MaxBuffer = 16 * 1024 * 1024;
        private readonly TcpClient _Client;
        private readonly NetworkStream _Stream;
        private byte[] _Buffer = new byte[16384];
        private int _Start = 0;
        private int _End = 0;
        private bool _Disposed = false;

        private RespConnection(TcpClient client)
        {
            _Client = client;
            _Stream = client.GetStream();
        }

        /// <summary>
        /// Connect, and select a container by name when one is given.
        /// </summary>
        /// <param name="host">Host.</param>
        /// <param name="port">Port.</param>
        /// <param name="container">Container for <c>PEPPERX.SELECT</c>, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The connection.</returns>
        /// <exception cref="SharedStoreException">The node refused the selection.</exception>
        public static async Task<RespConnection> ConnectAsync(string host, int port, string? container, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(host);
            TcpClient client = new TcpClient();
            client.NoDelay = true;
            try
            {
                await client.ConnectAsync(host, port, token).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }

            RespConnection connection = new RespConnection(client);
            if (container != null)
            {
                try
                {
                    CommandReply reply = (await connection.SendAsync(new List<string[]> { new string[] { "PEPPERX.SELECT", container } }, token).ConfigureAwait(false))[0];
                    if (reply.IsError) throw new SharedStoreException("PEPPERX.SELECT " + container + " failed: " + Text(reply));
                }
                catch
                {
                    connection.Dispose();
                    throw;
                }
            }

            return connection;
        }

        /// <summary>
        /// Send commands in one write and read one reply for each.
        /// </summary>
        /// <param name="commands">Commands, each as its arguments.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Replies in order.</returns>
        public async Task<List<CommandReply>> SendAsync(IReadOnlyList<string[]> commands, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(commands);
            await WriteAsync(commands, token).ConfigureAwait(false);
            List<CommandReply> replies = new List<CommandReply>(commands.Count);
            for (int i = 0; i < commands.Count; i++) replies.Add(await ReadAsync(token).ConfigureAwait(false));
            return replies;
        }

        /// <summary>
        /// Send commands without reading replies (for subscribe mode).
        /// </summary>
        /// <param name="commands">Commands.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task WriteAsync(IReadOnlyList<string[]> commands, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(commands);
            StringBuilder sb = new StringBuilder();
            foreach (string[] command in commands)
            {
                sb.Append('*').Append(command.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                foreach (string arg in command)
                {
                    sb.Append('$').Append(Encoding.UTF8.GetByteCount(arg).ToString(CultureInfo.InvariantCulture)).Append("\r\n").Append(arg).Append("\r\n");
                }
            }

            byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
            await _Stream.WriteAsync(data, token).ConfigureAwait(false);
            await _Stream.FlushAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the next reply (or pushed message).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        /// <exception cref="SharedStoreException">The connection closed or sent something unparseable.</exception>
        public async Task<CommandReply> ReadAsync(CancellationToken token = default)
        {
            while (true)
            {
                if (_End > _Start)
                {
                    CommandReply? reply;
                    int consumed;
                    long needed;
                    string? error;
                    RespParseStatusEnum status = RespReplyReader.TryRead(new ReadOnlySpan<byte>(_Buffer, _Start, _End - _Start), out reply, out consumed, out needed, out error);
                    if (status == RespParseStatusEnum.Error) throw new SharedStoreException("Unparseable reply from the node: " + error);
                    if (status == RespParseStatusEnum.Complete && reply != null)
                    {
                        _Start += consumed;
                        if (_Start == _End)
                        {
                            _Start = 0;
                            _End = 0;
                        }

                        return reply;
                    }
                }

                if (_End == _Buffer.Length)
                {
                    if (_Start > 0)
                    {
                        Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, _End - _Start);
                        _End -= _Start;
                        _Start = 0;
                    }
                    else
                    {
                        if (_Buffer.Length >= _MaxBuffer) throw new SharedStoreException("Reply larger than " + _MaxBuffer + " bytes.");
                        byte[] bigger = new byte[_Buffer.Length * 2];
                        Buffer.BlockCopy(_Buffer, 0, bigger, 0, _End);
                        _Buffer = bigger;
                    }
                }

                int read = await _Stream.ReadAsync(_Buffer.AsMemory(_End, _Buffer.Length - _End), token).ConfigureAwait(false);
                if (read == 0) throw new SharedStoreException("The node closed the connection.");
                _End += read;
            }
        }

        /// <summary>
        /// A reply's text (simple, bulk, error, or verbatim string), or null.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>Text, or null.</returns>
        public static string? Text(CommandReply reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            return reply.Bytes == null ? null : Encoding.UTF8.GetString(reply.Bytes);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Stream.Dispose();
            _Client.Dispose();
        }
    }
}
