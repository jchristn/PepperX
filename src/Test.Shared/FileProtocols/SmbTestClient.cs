namespace Test.Shared.FileProtocols
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;

    /// <summary>
    /// One SMB client connection to a PepperX SMB listener with one share connected, for the SMB suites
    /// (archive/FILE_PROTOCOLS_PLAN.md FP8.5). <see cref="Share"/> is the library's path-level facade; <see cref="Connection"/> and
    /// <see cref="Tree"/> are the request-level client for opens with share modes, oplocks, leases, and writes at offsets.
    /// </summary>
    public sealed class SmbTestClient : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Generic read and write access (GENERIC_READ | GENERIC_WRITE).
        /// </summary>
        public const uint ReadWrite = 0xC0000000U;

        /// <summary>
        /// Generic read access.
        /// </summary>
        public const uint ReadOnly = 0x80000000U;

        /// <summary>
        /// Share read, write, and delete.
        /// </summary>
        public const uint ShareAll = 0x7U;

        /// <summary>
        /// Share nothing.
        /// </summary>
        public const uint ShareNone = 0x0U;

        /// <summary>
        /// The client.
        /// </summary>
        public OpenCifsClient Client { get; }

        /// <summary>
        /// The path-level share facade.
        /// </summary>
        public OpenCifsShareSession Share { get; }

        /// <summary>
        /// The request-level client.
        /// </summary>
        public OpenCifsClientConnection Connection
        {
            get
            {
                return Client.AdvancedConnection;
            }
        }

        /// <summary>
        /// The tree connect of <see cref="Connection"/> to the share.
        /// </summary>
        public OpenCifsClientTreeHandle Tree { get; }

        #endregion

        #region Private-Members

        private const int _RequestTimeoutMs = 60000;
        private const int _WriteChunkBytes = 65536;
        private const string _GuestUser = "guest";
        private const string _GuestPassword = "guest";

        #endregion

        #region Constructors-and-Factories

        private SmbTestClient(OpenCifsClient client, OpenCifsShareSession share, OpenCifsClientTreeHandle tree)
        {
            Client = client;
            Share = share;
            Tree = tree;
        }

        /// <summary>
        /// Connect with an account (or as the guest when <paramref name="user"/> is null) and connect a share. Signing and
        /// encryption are used when signed in, and off for the guest, who has no session key.
        /// </summary>
        /// <param name="port">Listener port on 127.0.0.1.</param>
        /// <param name="share">Share name.</param>
        /// <param name="user">Account name, or null for the guest.</param>
        /// <param name="password">Password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="maximumDialect">Highest dialect to offer.</param>
        /// <param name="encryption">Whether the client offers SMB 3 encryption.</param>
        /// <param name="signing">Whether a signed-in client requires signing. A server that makes it a guest cannot sign.</param>
        /// <returns>Connected client.</returns>
        public static Task<SmbTestClient> ConnectAsync(int port, string share, string? user, string? password, CancellationToken token, SmbDialect maximumDialect = SmbDialect.Smb311, bool encryption = true, bool signing = true)
        {
            return ConnectAsync(port, share, new OpenCifsClientCredential { UserName = user ?? _GuestUser, Password = password ?? _GuestPassword }, user == null, token, maximumDialect, encryption, signing);
        }

        /// <summary>
        /// Connect with a credential of any kind, such as a Kerberos ticket, and connect a share.
        /// </summary>
        /// <param name="port">Listener port on 127.0.0.1.</param>
        /// <param name="share">Share name.</param>
        /// <param name="credential">Credential.</param>
        /// <param name="guest">Whether it is the guest's, who has no session key to sign with.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="maximumDialect">Highest dialect to offer.</param>
        /// <param name="encryption">Whether the client offers SMB 3 encryption.</param>
        /// <param name="signing">Whether a signed-in client requires signing. A server that makes it a guest cannot sign.</param>
        /// <returns>Connected client.</returns>
        public static async Task<SmbTestClient> ConnectAsync(int port, string share, OpenCifsClientCredential credential, bool guest, CancellationToken token, SmbDialect maximumDialect = SmbDialect.Smb311, bool encryption = true, bool signing = true)
        {
            OpenCifsClient client = new OpenCifsClientBuilder()
                .WithServer("127.0.0.1", port)
                .WithDialectRange(SmbDialect.Smb2002, maximumDialect)
                .WithSigningRequired(!guest && signing)
                .WithPreferredEncryption(!guest && encryption)
                .WithRequestTimeoutMs(_RequestTimeoutMs)
                .Build();
            try
            {
                await client.ConnectAsync(credential, token).ConfigureAwait(false);
                OpenCifsShareSession session = await client.OpenShareAsync(share, token).ConfigureAwait(false);
                OpenCifsClientTreeHandle tree = await client.AdvancedConnection.TreeConnectAsync(share, token).ConfigureAwait(false);
                return new SmbTestClient(client, session, tree);
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Open or create a file with the request-level client.
        /// </summary>
        /// <param name="path">Path in the share, with backslashes or slashes.</param>
        /// <param name="access">Desired access.</param>
        /// <param name="shareAccess">Share access.</param>
        /// <param name="disposition">Create disposition.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="oplock">Requested oplock.</param>
        /// <param name="options">Create options.</param>
        /// <returns>Open.</returns>
        public Task<OpenCifsClientOpenHandle> OpenAsync(string path, uint access, uint shareAccess, Smb2CreateDisposition disposition, CancellationToken token, Smb2OplockLevel oplock = Smb2OplockLevel.None, Smb2CreateOptions options = Smb2CreateOptions.NonDirectoryFile)
        {
            return Connection.OpenAsync(Tree, Native(path), access, FileAttributes.Normal, shareAccess, disposition, options, token, oplock);
        }

        /// <summary>
        /// Write at an offset, flush, and close: the file is committed when this returns.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteAtAsync(string path, long offset, byte[] data, CancellationToken token)
        {
            OpenCifsClientOpenHandle open = await OpenAsync(path, ReadWrite, ShareAll, Smb2CreateDisposition.OpenIf, token).ConfigureAwait(false);
            try
            {
                // Every SMB2 server takes writes of 64 KiB; larger ones depend on the negotiated maximum.
                for (int done = 0; done < data.Length; done += _WriteChunkBytes)
                {
                    int count = Math.Min(_WriteChunkBytes, data.Length - done);
                    byte[] chunk = count == data.Length ? data : data.AsSpan(done, count).ToArray();
                    await Connection.WriteAsync(open, chunk, (ulong)(offset + done), token).ConfigureAwait(false);
                }
                await Connection.FlushAsync(open, token).ConfigureAwait(false);
            }
            finally
            {
                await Connection.CloseAsync(open, false, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The path with backslashes, as SMB names it.
        /// </summary>
        /// <param name="path">Path with slashes.</param>
        /// <returns>Path with backslashes.</returns>
        public static string Native(string path)
        {
            return path.Replace('/', '\\').TrimStart('\\');
        }

        /// <summary>
        /// Disconnect.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            try
            {
                await Share.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The listener may be gone already.
            }
            await Client.DisposeAsync().ConfigureAwait(false);
        }

        #endregion
    }
}
