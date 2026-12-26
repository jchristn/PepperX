namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;

    /// <summary>
    /// A client that watches a folder of a share with CHANGE_NOTIFY, as Windows Explorer does, and keeps what it is told. It
    /// has a connection of its own, because a pending notification occupies the test client's connection.
    /// </summary>
    public sealed class SmbWatcher : IAsyncDisposable
    {
        #region Private-Members

        private const uint _ListAccess = 0x00100081U;
        private const FileNotifyChangeFilter _Everything = FileNotifyChangeFilter.FileName | FileNotifyChangeFilter.DirName | FileNotifyChangeFilter.Attributes
            | FileNotifyChangeFilter.Size | FileNotifyChangeFilter.LastWrite;
        private static readonly TimeSpan _Limit = TimeSpan.FromSeconds(20);
        private readonly SmbTestClient _Client;
        private readonly OpenCifsClientOpenHandle _Folder;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<string> _Seen = new List<string>();
        private readonly Task _Reader;

        #endregion

        #region Constructors-and-Factories

        private SmbWatcher(SmbTestClient client, OpenCifsClientOpenHandle folder)
        {
            _Client = client;
            _Folder = folder;
            _Reader = Task.Run(ReadAsync);
        }

        /// <summary>
        /// Watch a folder and everything under it.
        /// </summary>
        /// <param name="port">SMB port.</param>
        /// <param name="share">Share.</param>
        /// <param name="folder">Folder in the share; empty for its root.</param>
        /// <param name="user">Account.</param>
        /// <param name="password">Its password.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The watcher.</returns>
        public static async Task<SmbWatcher> StartAsync(int port, string share, string folder, string user, string password, CancellationToken token)
        {
            SmbTestClient client = await SmbTestClient.ConnectAsync(port, share, user, password, token).ConfigureAwait(false);
            try
            {
                OpenCifsClientOpenHandle open = await client.OpenAsync(folder, _ListAccess, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, token, Smb2OplockLevel.None, Smb2CreateOptions.DirectoryFile).ConfigureAwait(false);
                SmbWatcher watcher = new SmbWatcher(client, open);
                // The first request starts the watch; give it time to arrive.
                await Task.Delay(500, token).ConfigureAwait(false);
                return watcher;
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a change and wait until the watcher has been told of every line expected, in any order.
        /// </summary>
        /// <param name="what">Description of the change.</param>
        /// <param name="change">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="expected">Lines such as <c>Added docs\a.txt</c>.</param>
        /// <returns>Every line the watcher was told since the change.</returns>
        public async Task<List<string>> ExpectAsync(string what, Func<Task> change, CancellationToken token, params string[] expected)
        {
            lock (_Seen) _Seen.Clear();
            await change().ConfigureAwait(false);
            bool told = await TestWait.UntilAsync(() => Array.TrueForAll(expected, Snapshot().Contains) || _Reader.IsCompleted, token, _Limit).ConfigureAwait(false);
            List<string> seen = Snapshot();
            if (!told || !Array.TrueForAll(expected, seen.Contains))
                throw new InvalidOperationException(what + ": expected [" + String.Join(", ", expected) + "], the watcher was told [" + String.Join(", ", seen) + "]" + (_Reader.Exception == null ? String.Empty : " and failed: " + _Reader.Exception.InnerException?.Message));
            return seen;
        }

        /// <summary>
        /// What the watcher has been told since the last change began.
        /// </summary>
        /// <returns>A copy.</returns>
        public List<string> Snapshot()
        {
            lock (_Seen) return new List<string>(_Seen);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            _Stop.Cancel();
            try
            {
                await _Reader.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Cancelled, or the server is gone.
            }
            await _Client.DisposeAsync().ConfigureAwait(false);
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task ReadAsync()
        {
            while (!_Stop.IsCancellationRequested)
            {
                FileNotifyInformation[] entries = await _Client.Connection.ChangeNotifyAsync(_Folder, _Everything, true, 65536, _Stop.Token).ConfigureAwait(false);
                lock (_Seen)
                {
                    foreach (FileNotifyInformation entry in entries) _Seen.Add(entry.Action + " " + entry.FileName);
                    if (entries.Length == 0) _Seen.Add("Rescan");
                }
            }
        }

        #endregion
    }
}
