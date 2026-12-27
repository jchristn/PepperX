namespace Test.Shared.FileProtocols
{
    using System;
    using System.Buffers.Binary;
    using System.IO;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Generated;
    using OpenNFS.Rpc.RpcMessages;
    using OpenNFS.Rpc.Security.Kerberos;
    using OpenNFS.Rpc.Security.RpcSecGss;

    /// <summary>
    /// An NFSv3 client that signs in with a Kerberos ticket (RFC 2203, RFC 4121) as the Linux kernel does once rpc.gssd gave it the
    /// context, with any of krb5, krb5i, and krb5p for each call. One connection and one context to one port. Not thread-safe.
    /// </summary>
    internal sealed class NfsKerberosClient : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The bytes of the last call sent, as a listener on the network would have them.
        /// </summary>
        public byte[] LastSent { get; private set; } = Array.Empty<byte>();

        #endregion

        #region Private-Members

        private const uint _Mount = 100005;
        private const uint _Nfs = 100003;
        private const uint _Version = 3;
        private const int _AuthenticatorKeyUsage = 11;
        private const uint _LastFragment = 0x80000000;
        private readonly TcpClient _Client;
        private readonly Stream _Stream;
        private uint _Xid = (uint)RandomNumberGenerator.GetInt32(1, Int32.MaxValue);
        private KerberosKey? _Key;
        private ReadOnlyMemory<byte> _Handle;
        private ulong _TokenSequence;
        private uint _Sequence = 0;

        #endregion

        #region Constructors-and-Factories

        private NfsKerberosClient(TcpClient client)
        {
            _Client = client;
            _Stream = client.GetStream();
        }

        /// <summary>
        /// Connect without signing in.
        /// </summary>
        /// <param name="port">Port on this host.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public static async Task<NfsKerberosClient> ConnectAsync(int port, CancellationToken token)
        {
            TcpClient client = new TcpClient();
            try
            {
                await client.ConnectAsync("127.0.0.1", port, token).ConfigureAwait(false);
                return new NfsKerberosClient(client);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Sign in with a ticket.
        /// </summary>
        /// <param name="ticket">Ticket.</param>
        /// <param name="mount">Whether the port is the MOUNT port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The GSS major status; <see cref="RpcSecGssMajorStatus.Complete"/> when signed in.</returns>
        public async Task<RpcSecGssMajorStatus> SignInAsync(NfsKerberosTicket ticket, bool mount, CancellationToken token)
        {
            KerberosEncryptionType type = ticket.SessionKey.EncryptionType;
            _Key = new KerberosKey(type, KerberosCryptography.GenerateRandomKey(type));
            _TokenSequence = (ulong)RandomNumberGenerator.GetInt32(1, 0x3FFFFFFF);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            KerberosAuthenticator authenticator = new KerberosAuthenticator
            {
                ClientRealm = ticket.ClientRealm,
                ClientName = ticket.ClientName,
                ClientTime = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()),
                Microseconds = RandomNumberGenerator.GetInt32(0, 1000000),
                Subkey = _Key,
                SequenceNumber = (uint)_TokenSequence,
                ChecksumType = KerberosGssChecksum.ChecksumType,
                Checksum = new KerberosGssChecksum { Flags = KerberosGssChecksum.FlagIntegrity | KerberosGssChecksum.FlagConfidentiality | KerberosGssChecksum.FlagMutual }.Encode()
            };
            KerberosApRequest request = new KerberosApRequest
            {
                Options = KerberosApRequest.OptionMutualRequired,
                Ticket = ticket.Ticket,
                Authenticator = new KerberosEncryptedData
                {
                    EncryptionType = (int)type,
                    Cipher = KerberosCryptography.Encrypt(type, ticket.SessionKey.KeyValue.ToArray(), _AuthenticatorKeyUsage, KerberosMessageCodec.EncodeAuthenticator(authenticator))
                }
            };
            byte[] gss = KerberosGssToken.Wrap(KerberosGssToken.TokenIdApRequest, KerberosMessageCodec.EncodeApRequest(request), KerberosGssToken.KerberosV5Oid);
            opaque_auth credential = RpcSecGssCredentialCodec.Write(new RpcSecGssCredentialBody(RpcSecGssProtocolConstants.Version, RpcSecGssProcedure.Init, 0, RpcSecGssService.None, ReadOnlyMemory<byte>.Empty));
            RpcMessageEnvelope call = RpcMessageFactory.CreateCall(++_Xid, mount ? _Mount : _Nfs, _Version, 0, credential, RpcAuthenticationCodec.CreateNone(), RpcSecGssInitArgumentsCodec.Write(new RpcSecGssInitArguments(gss)));
            await SendAsync(RpcMessageCodec.Encode(call), token).ConfigureAwait(false);
            return await SignedInAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Send recorded bytes.
        /// </summary>
        /// <param name="message">A message that <see cref="LastSent"/> gave.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task SendAsync(byte[] message, CancellationToken token)
        {
            LastSent = message;
            byte[] frame = new byte[4 + message.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame, _LastFragment | (uint)message.Length);
            message.CopyTo(frame, 4);
            await _Stream.WriteAsync(frame, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the answer to a sign-in.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The GSS major status.</returns>
        public async Task<RpcSecGssMajorStatus> SignedInAsync(CancellationToken token)
        {
            RpcSecGssInitResult result = RpcSecGssInitResultCodec.Read((await ReceiveAsync(token).ConfigureAwait(false)).ProcedurePayload);
            _Handle = result.ContextHandle.ToArray();
            return result.MajorStatus;
        }

        /// <summary>
        /// Whether an answer arrives.
        /// </summary>
        /// <param name="wait">How long to wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when one did.</returns>
        public async Task<bool> AnsweredAsync(TimeSpan wait, CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(wait);
                try
                {
                    await ReceiveAsync(limit.Token).ConfigureAwait(false);
                    return true;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return false;
                }
                catch (IOException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// MOUNT an export.
        /// </summary>
        /// <param name="path">Export path.</param>
        /// <param name="service">Protection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>MOUNT status, and the root's handle when it is 0.</returns>
        public async Task<(uint Status, byte[] Handle)> MountAsync(string path, RpcSecGssService service, CancellationToken token)
        {
            byte[] answer = await CallAsync(_Mount, 1, Opaque(Encoding.UTF8.GetBytes(path)), service, token).ConfigureAwait(false);
            uint status = Word(answer, 0);
            return (status, status == 0 ? answer.AsSpan(8, (int)Word(answer, 4)).ToArray() : Array.Empty<byte>());
        }

        /// <summary>
        /// Look up a name.
        /// </summary>
        /// <param name="folder">Handle of the folder.</param>
        /// <param name="name">Name.</param>
        /// <param name="service">Protection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NFSv3 status, and the handle when it is 0.</returns>
        public async Task<(uint Status, byte[] Handle)> LookupAsync(byte[] folder, string name, RpcSecGssService service, CancellationToken token)
        {
            byte[] answer = await CallAsync(_Nfs, 3, Join(Opaque(folder), Opaque(Encoding.UTF8.GetBytes(name))), service, token).ConfigureAwait(false);
            uint status = Word(answer, 0);
            return (status, status == 0 ? answer.AsSpan(8, (int)Word(answer, 4)).ToArray() : Array.Empty<byte>());
        }

        /// <summary>
        /// Read the start of a file.
        /// </summary>
        /// <param name="file">Handle.</param>
        /// <param name="service">Protection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NFSv3 status, and the text when it is 0.</returns>
        public async Task<(uint Status, string Text)> ReadAsync(byte[] file, RpcSecGssService service, CancellationToken token)
        {
            byte[] answer = await CallAsync(_Nfs, 6, Join(Opaque(file), Words(0, 0, 4096)), service, token).ConfigureAwait(false);
            uint status = Word(answer, 0);
            if (status != 0) return (status, String.Empty);
            int at = 8 + (Word(answer, 4) != 0 ? 84 : 0);
            return (status, Encoding.UTF8.GetString(answer, at + 12, (int)Word(answer, at + 8)));
        }

        /// <summary>
        /// Write text at the start of a file, to stable storage.
        /// </summary>
        /// <param name="file">Handle.</param>
        /// <param name="text">Text.</param>
        /// <param name="service">Protection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NFSv3 status.</returns>
        public async Task<uint> WriteAsync(byte[] file, string text, RpcSecGssService service, CancellationToken token)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            return Word(await CallAsync(_Nfs, 7, Join(Opaque(file), Words(0, 0, (uint)data.Length, 2), Opaque(data)), service, token).ConfigureAwait(false), 0);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            _Client.Dispose();
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private async Task<byte[]> CallAsync(uint program, uint procedure, byte[] arguments, RpcSecGssService service, CancellationToken token)
        {
            uint sequence = ++_Sequence;
            byte[] sequenced = Join(Words(sequence), arguments);
            byte[] payload = service switch
            {
                RpcSecGssService.Integrity => RpcSecGssIntegrityDataCodec.Write(new RpcSecGssIntegrityData(sequenced, Mic(sequenced))),
                RpcSecGssService.Privacy => RpcSecGssPrivacyDataCodec.Write(new RpcSecGssPrivacyData(KerberosPerMessageToken.Wrap(_Key!.EncryptionType, _Key.KeyValue, false, false, _TokenSequence++, sequenced))),
                _ => arguments
            };
            opaque_auth credential = RpcSecGssCredentialCodec.Write(new RpcSecGssCredentialBody(RpcSecGssProtocolConstants.Version, RpcSecGssProcedure.Data, sequence, service, _Handle));
            uint xid = ++_Xid;
            RpcMessageEnvelope unsigned = RpcMessageFactory.CreateCall(xid, program, _Version, procedure, credential, RpcAuthenticationCodec.CreateNone(), payload);
            byte[] mic = Mic(RpcSecGssVerifierCodec.WriteCallHeaderChecksumInput(unsigned.Header));
            await SendAsync(RpcMessageCodec.Encode(RpcMessageFactory.CreateCall(xid, program, _Version, procedure, credential, RpcSecGssVerifierCodec.WriteCallVerifier(mic), payload)), token).ConfigureAwait(false);
            RpcMessageEnvelope reply = await ReceiveAsync(token).ConfigureAwait(false);
            if (service == RpcSecGssService.Integrity) return RpcSecGssIntegrityDataCodec.Read(reply.ProcedurePayload).SequencedPayload.Slice(4).ToArray();
            if (service != RpcSecGssService.Privacy) return reply.ProcedurePayload.ToArray();
            bool opened = KerberosPerMessageToken.TryUnwrap(_Key!.EncryptionType, _Key.KeyValue, true, false, RpcSecGssPrivacyDataCodec.Read(reply.ProcedurePayload).WrappedPayload.Span, out byte[]? plain, out bool sealedAnswer);
            Check.True(opened && sealedAnswer, "the answer to a krb5p call is sealed");
            return plain!.AsSpan(4).ToArray();
        }

        private byte[] Mic(ReadOnlySpan<byte> message)
        {
            return KerberosPerMessageToken.GetMic(_Key!.EncryptionType, _Key.KeyValue, false, false, _TokenSequence++, message);
        }

        private async Task<RpcMessageEnvelope> ReceiveAsync(CancellationToken token)
        {
            using (MemoryStream message = new MemoryStream())
            {
                while (true)
                {
                    byte[] head = new byte[4];
                    await _Stream.ReadExactlyAsync(head, token).ConfigureAwait(false);
                    uint length = BinaryPrimitives.ReadUInt32BigEndian(head);
                    byte[] fragment = new byte[length & ~_LastFragment];
                    await _Stream.ReadExactlyAsync(fragment, token).ConfigureAwait(false);
                    message.Write(fragment);
                    if ((length & _LastFragment) != 0) break;
                }

                RpcMessageEnvelope reply = RpcMessageCodec.Decode(message.ToArray());
                if (reply.Header.body?.rbody?.areply == null) throw new UnauthorizedAccessException("The server rejected the call's credential.");
                return reply;
            }
        }

        private static byte[] Opaque(byte[] value)
        {
            byte[] bytes = new byte[4 + ((value.Length + 3) & ~3)];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value.Length);
            value.CopyTo(bytes, 4);
            return bytes;
        }

        private static byte[] Words(params uint[] values)
        {
            byte[] bytes = new byte[4 * values.Length];
            for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4 * i), values[i]);
            return bytes;
        }

        private static byte[] Join(params byte[][] parts)
        {
            using (MemoryStream joined = new MemoryStream())
            {
                foreach (byte[] part in parts) joined.Write(part);
                return joined.ToArray();
            }
        }

        private static uint Word(byte[] bytes, int offset)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
        }

        #endregion
    }
}
