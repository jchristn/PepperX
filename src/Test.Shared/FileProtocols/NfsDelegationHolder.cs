namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Protocol.V41.Generated;
    using OpenNFS.Server.State;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Server;

    /// <summary>
    /// An NFSv4 client that holds a read delegation of a file, and says whether a change took it back before it was answered.
    /// </summary>
    public sealed class NfsDelegationHolder : IAsyncDisposable
    {
        /// <summary>
        /// The client.
        /// </summary>
        public NfsDelegationClient Client { get; }

        private static readonly TimeSpan _GrantWait = TimeSpan.FromSeconds(20);
        private readonly PepperXServer _Server;
        private readonly string _Container;
        private string _ContainerId = String.Empty;

        private NfsDelegationHolder(NfsDelegationClient client, PepperXServer server, string container)
        {
            Client = client;
            _Server = server;
            _Container = container;
        }

        /// <summary>
        /// Connect to a node.
        /// </summary>
        /// <param name="server">Node.</param>
        /// <param name="port">Its NFS port.</param>
        /// <param name="container">Container, exported under its own name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="answer">What the client does when a delegation is recalled.</param>
        /// <param name="minor">Minor version.</param>
        /// <param name="name">What the client calls itself.</param>
        /// <returns>Holder.</returns>
        public static async Task<NfsDelegationHolder> ConnectAsync(PepperXServer server, int port, string container, CancellationToken token, NfsRecallAnswerEnum answer = NfsRecallAnswerEnum.Return, uint minor = 1, string? name = null)
        {
            return new NfsDelegationHolder(await NfsDelegationClient.ConnectAsync(port, token, name, minor, true, answer).ConfigureAwait(false), server, container);
        }

        /// <summary>
        /// Open a file to read until the open comes with a delegation, which stays after the file is closed.
        /// </summary>
        /// <param name="path">Path in the container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open, closed.</returns>
        public async Task<NfsDelegatedOpen> HoldAsync(string path, CancellationToken token)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (true)
            {
                NfsDelegatedOpen open = await Client.OpenAsync(_Container + "/" + path, 1, token).ConfigureAwait(false);
                if (open.Status == nfsstat4.NFS4_OK) await Client.CloseAsync(open, token).ConfigureAwait(false);
                if (open.Delegation != null) return open;
                if (watch.Elapsed > _GrantWait) throw new InvalidOperationException("No delegation of " + path + ": the last open answered " + open.Status);
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The delegations of the container's files in the state store, whichever node gave them out.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>How many.</returns>
        public async Task<int> StoredAsync(CancellationToken token)
        {
            string id = (await _Server.NfsExports!.ServedAsync(token).ConfigureAwait(false)).FirstOrDefault(e => e.ContainerName == _Container)?.ContainerId ?? _ContainerId;
            _ContainerId = id;
            IReadOnlyList<NfsStateDelegation> held = await _Server.FileState!.Nfs.ListDelegationsAsync(id, null, 100, token).ConfigureAwait(false);
            return held.Count;
        }

        /// <summary>
        /// Hold a delegation, make a change, and see whether it was returned before the change was answered.
        /// </summary>
        /// <param name="what">Names the change.</param>
        /// <param name="path">File.</param>
        /// <param name="change">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="kept">The change is none, so the delegation stays.</param>
        /// <returns>What went wrong, or null.</returns>
        public async Task<string?> TryAsync(string what, string path, Func<Task> change, CancellationToken token, bool kept = false)
        {
            NfsDelegatedOpen open;
            try
            {
                open = await HoldAsync(path, token).ConfigureAwait(false);
            }
            catch (InvalidOperationException e)
            {
                return what + ": " + e.Message;
            }
            int recalls = Client.Recalls;
            Stopwatch watch = Stopwatch.StartNew();
            await change().ConfigureAwait(false);
            TimeSpan took = watch.Elapsed;
            int left = await StoredAsync(token).ConfigureAwait(false);
            int asked = Client.Recalls - recalls;
            if (kept)
            {
                if (left == 0 || asked > 0) return what + " took the delegation away";
                await Client.ReturnAsync(open, token).ConfigureAwait(false);
                return null;
            }
            if (left > 0) return what + " was answered while the client held its delegation";
            if (asked == 0) return what + " did not ask the client";
            if (took > TimeSpan.FromSeconds(5)) return what + " waited " + took.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s for a client that answers";
            return null;
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync()
        {
            return Client.DisposeAsync();
        }
    }
}
