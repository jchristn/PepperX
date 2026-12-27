namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// The non-public members of OpenCIFS.Server 0.4.0 that a controller needs, all in this class.
    /// </summary>
    /// <remarks>
    /// The library has no public way to say that a file changed outside SMB, which CHANGE_NOTIFY needs, or to learn that a lost
    /// connection's durable handles are still being put aside. <see cref="Probe"/> calls each member once when the listener
    /// starts: with a library version that no longer has them, SMB still works and only these two features are off.
    /// </remarks>
    internal sealed class SmbServerInternals
    {
        #region Internal-Members

        /// <summary>
        /// Whether the library has the members.
        /// </summary>
        internal bool Available { get; private set; } = false;

        #endregion

        #region Private-Members

        private static readonly TimeSpan _PollInterval = TimeSpan.FromMilliseconds(2);
        private readonly OpenCifsServerSharedState _State;
        private readonly OpenCifsServerHost _Publisher;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">The listener's shared state.</param>
        /// <param name="publisher">A host of that state that serves no connection; what it publishes reaches the clients of every host.</param>
        internal SmbServerInternals(OpenCifsServerSharedState state, OpenCifsServerHost publisher)
        {
            _State = state ?? throw new ArgumentNullException(nameof(state));
            _Publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Call each member before there are clients, and set <see cref="Available"/>.
        /// </summary>
        /// <returns>What is missing, or null.</returns>
        internal string? Probe()
        {
            try
            {
                _ = HostsOf(_State).Count;
                _ = Disconnected(_Publisher);
                PublishName(_Publisher, "\\-", false, FileNotifyAction.Added);
                PublishModified(_Publisher, "\\-", FileNotifyChangeFilter.None);
                PublishRename(_Publisher, "\\-", "\\--", false, StringComparison.Ordinal);
                Available = true;
                return null;
            }
            catch (Exception ex) when (ex is MissingMemberException || ex is TypeLoadException || ex is BadImageFormatException)
            {
                Available = false;
                return ex.Message;
            }
        }

        /// <summary>
        /// Wait until the connections that are lost now have closed their files and put their durable handles aside, so that a
        /// client that reconnects finds them.
        /// </summary>
        /// <param name="limit">The longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the limit passed first.</returns>
        internal async Task<bool> WaitForLostConnectionsAsync(TimeSpan limit, CancellationToken token)
        {
            if (!Available) return true;
            List<OpenCifsServerHost>? lost = null;
            foreach (OpenCifsServerHost host in HostsOf(_State))
            {
                if (Disconnected(host)) (lost ??= new List<OpenCifsServerHost>()).Add(host);
            }
            if (lost == null) return true;

            DateTime deadline = DateTime.UtcNow.Add(limit);
            while (true)
            {
                // A host leaves the list when its cleanup is done. Connections lost since are not waited for.
                HashSet<OpenCifsServerHost> registered = new HashSet<OpenCifsServerHost>(HostsOf(_State));
                if (!lost.Exists(registered.Contains)) return true;
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(_PollInterval, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Tell the clients that watch a folder of an added or removed name.
        /// </summary>
        /// <param name="fullPath">Share and path, <c>\share\folder\name</c>.</param>
        /// <param name="isDirectory">Whether the name is a folder.</param>
        /// <param name="action">Added or Removed.</param>
        internal void NameChanged(string fullPath, bool isDirectory, FileNotifyAction action)
        {
            if (Available) PublishName(_Publisher, fullPath, isDirectory, action);
        }

        /// <summary>
        /// Tell the clients that watch a folder of changed contents or attributes.
        /// </summary>
        /// <param name="fullPath">Share and path.</param>
        /// <param name="filter">What changed.</param>
        internal void Modified(string fullPath, FileNotifyChangeFilter filter)
        {
            if (Available) PublishModified(_Publisher, fullPath, filter);
        }

        /// <summary>
        /// Tell the clients that watch a folder of a rename inside a share.
        /// </summary>
        /// <param name="oldFullPath">Share and old path.</param>
        /// <param name="newFullPath">Share and new path.</param>
        /// <param name="isDirectory">Whether it is a folder.</param>
        /// <param name="ignoreCase">Whether the container ignores case.</param>
        internal void Renamed(string oldFullPath, string newFullPath, bool isDirectory, bool ignoreCase)
        {
            if (Available) PublishRename(_Publisher, oldFullPath, newFullPath, isDirectory, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        #endregion

        #region Private-Methods

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Hosts")]
        private static extern IReadOnlyList<OpenCifsServerHost> HostsOf(OpenCifsServerSharedState state);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_TransportDisconnected")]
        private static extern ref bool Disconnected(OpenCifsServerHost host);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PublishNameChangeNotification")]
        private static extern void PublishName(OpenCifsServerHost host, string fullPath, bool isDirectory, FileNotifyAction action);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PublishModifiedNotification")]
        private static extern void PublishModified(OpenCifsServerHost host, string fullPath, FileNotifyChangeFilter filter);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PublishRenameNotification")]
        private static extern void PublishRename(OpenCifsServerHost host, string oldFullPath, string newFullPath, bool isDirectory, StringComparison comparison);

        #endregion
    }
}
