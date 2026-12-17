namespace Test.Performance
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// Reads what a PostgreSQL client sends on one connection (protocol 3, not encrypted) and reports the statements
    /// that it executes. Not thread-safe: one connection, one reader.
    /// </summary>
    public sealed class PgMessageParser
    {
        #region Private-Members

        private const int _ProtocolVersion3 = 196608;
        private const int _CancelRequest = 80877102;
        private readonly PgProxyCounters _Counters;
        private readonly Dictionary<string, string> _Statements = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _Portals = new Dictionary<string, string>(StringComparer.Ordinal);
        private byte[] _Buffer = new byte[8192];
        private int _Length = 0;
        private bool _Started = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="counters">Counters that get the statements.</param>
        public PgMessageParser(PgProxyCounters counters)
        {
            _Counters = counters ?? throw new ArgumentNullException(nameof(counters));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the next bytes of the client. They may end in the middle of a message.
        /// </summary>
        /// <param name="data">Bytes.</param>
        public void Feed(ReadOnlySpan<byte> data)
        {
            if (_Length + data.Length > _Buffer.Length) Array.Resize(ref _Buffer, Math.Max(_Buffer.Length * 2, _Length + data.Length));
            data.CopyTo(_Buffer.AsSpan(_Length));
            _Length += data.Length;

            int position = 0;
            while (true)
            {
                // The messages before the session starts have no type byte.
                int header = _Started ? 1 : 0;
                if (_Length - position < header + 4) break;
                int size = BinaryPrimitives.ReadInt32BigEndian(_Buffer.AsSpan(position + header, 4));
                if (size < 4) throw new InvalidOperationException("A PostgreSQL message of " + size + " bytes: the connection is not the plain protocol 3.");
                if (_Length - position < header + size) break;
                ReadOnlySpan<byte> body = _Buffer.AsSpan(position + header + 4, size - 4);
                if (_Started)
                {
                    Message((char)_Buffer[position], body);
                }
                else if (body.Length >= 4)
                {
                    // SSLRequest and GSSENCRequest are refused by the server without encryption; the startup follows.
                    int code = BinaryPrimitives.ReadInt32BigEndian(body);
                    if (code >= _ProtocolVersion3 && code < _CancelRequest) _Started = true;
                }
                position += header + size;
            }
            if (position > 0)
            {
                Buffer.BlockCopy(_Buffer, position, _Buffer, 0, _Length - position);
                _Length -= position;
            }
        }

        #endregion

        #region Private-Methods

        private void Message(char type, ReadOnlySpan<byte> body)
        {
            string first;
            string second;
            switch (type)
            {
                case 'Q':
                    _Counters.Statement(Text(ref body));
                    break;
                case 'P':
                    first = Text(ref body);
                    _Statements[first] = Text(ref body);
                    break;
                case 'B':
                    first = Text(ref body);
                    second = Text(ref body);
                    _Portals[first] = _Statements.TryGetValue(second, out string? bound) ? bound : "(unknown statement)";
                    break;
                case 'E':
                    _Counters.Statement(_Portals.TryGetValue(Text(ref body), out string? executed) ? executed : "(unknown portal)");
                    break;
                default:
                    break;
            }
        }

        private static string Text(ref ReadOnlySpan<byte> body)
        {
            int end = body.IndexOf((byte)0);
            if (end < 0) end = body.Length;
            string text = Encoding.UTF8.GetString(body.Slice(0, end));
            body = body.Slice(Math.Min(body.Length, end + 1));
            return text;
        }

        #endregion
    }
}
