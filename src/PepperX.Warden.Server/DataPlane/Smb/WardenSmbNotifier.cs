namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Nfs;

    /// <summary>
    /// Tells the SMB clients that watch folders (CHANGE_NOTIFY) of changes made elsewhere (FP12.1): through any protocol, any
    /// connection, another Warden, or a node. It takes the nodes' object events (<see cref="NodeEventFeed"/>) and passes each to the
    /// connections of the tenant that owns the container, if their caller may read it. OpenCIFS itself reports to a connection what
    /// the connection did, so a client can hear of its own change twice. Events come at most once: what happens while the feed is
    /// not connected is not reported.
    /// </summary>
    internal sealed class WardenSmbNotifier : IAsyncDisposable
    {
        private const int _Capacity = 65536;
        private const int _MaxFolders = 65536;
        private const FileNotifyChangeFilter _ContentFilter = FileNotifyChangeFilter.Size | FileNotifyChangeFilter.LastWrite;
        private const FileNotifyChangeFilter _AttributeFilter = FileNotifyChangeFilter.Attributes | FileNotifyChangeFilter.LastWrite | FileNotifyChangeFilter.LastAccess;
        private readonly WardenSmbFrontend _Frontend;
        private readonly NodeEventFeed _Feed;
        private readonly Channel<ObjectEvent> _Queue = Channel.CreateBounded<ObjectEvent>(new BoundedChannelOptions(_Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
        // Folders known to exist, as container and path. A new name under one of them made no folder.
        private readonly ConcurrentDictionary<string, bool> _Folders = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly Task _Run;

        /// <summary>
        /// Instantiate and start.
        /// </summary>
        /// <param name="frontend">Frontend.</param>
        /// <param name="feed">The nodes' events.</param>
        public WardenSmbNotifier(WardenSmbFrontend frontend, NodeEventFeed feed)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            _Feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _Feed.Changed += OnChanged;
            _Feed.Interrupted += OnInterrupted;
            _Run = Task.Run(() => RunAsync(_Stop.Token));
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            _Feed.Changed -= OnChanged;
            _Feed.Interrupted -= OnInterrupted;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await _Run.ConfigureAwait(false);
            _Stop.Dispose();
        }

        private void OnInterrupted(object? sender, EventArgs args)
        {
            _Folders.Clear();
        }

        private void OnChanged(object? sender, ObjectEvent evt)
        {
            if (_Frontend.ConnectionCount == 0) return;
            switch (evt.EventType)
            {
                case ObjectEventTypeEnum.Written:
                case ObjectEventTypeEnum.Modified:
                case ObjectEventTypeEnum.MetadataUpdated:
                case ObjectEventTypeEnum.Deleted:
                case ObjectEventTypeEnum.Expired:
                case ObjectEventTypeEnum.Renamed:
                    break;
                default:
                    return;
            }

            if (!IsName(evt.Key, evt.KeyBase64) && !IsName(evt.PreviousKey, evt.PreviousKeyBase64)) return;
            if (!_Queue.Writer.TryWrite(evt)) WardenTelemetry.RecordBackendCall("smb_notify", "dropped");
        }

        private async Task RunAsync(CancellationToken token)
        {
            try
            {
                await foreach (ObjectEvent evt in _Queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        await NotifyAsync(evt, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
                    {
                        _Frontend.LogDebug("an SMB change notification failed: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private async Task NotifyAsync(ObjectEvent evt, CancellationToken token)
        {
            List<WardenSmbWatcher> watchers = new List<WardenSmbWatcher>();
            foreach (WardenSmbConnection connection in _Frontend.Connections)
            {
                WardenSmbFileSystem? share = connection.ShareOf(evt.ContainerName);
                if (share != null && await connection.MayWatchAsync(share.Container, token).ConfigureAwait(false)) watchers.Add(new WardenSmbWatcher(connection, share));
            }

            if (watchers.Count == 0) return;
            string? path = IsName(evt.Key, evt.KeyBase64) ? PathOf(evt.Key) : null;
            bool folder = evt.Key.EndsWith('/');
            switch (evt.EventType)
            {
                case ObjectEventTypeEnum.Renamed:
                {
                    string? previous = IsName(evt.PreviousKey, evt.PreviousKeyBase64) ? PathOf(evt.PreviousKey!) : null;
                    bool wasFolder = evt.PreviousKey != null && evt.PreviousKey.EndsWith('/');
                    if (wasFolder) ForgetUnder(evt.ContainerName, previous);
                    foreach (WardenSmbWatcher watcher in watchers)
                    {
                        if (path != null && previous != null) watcher.Renamed(previous, path, folder);
                        else if (previous != null) watcher.NameChanged(previous, wasFolder, FileNotifyAction.Removed);
                        else if (path != null) watcher.NameChanged(path, folder, FileNotifyAction.Added);
                    }

                    if (previous != null) await TellGoneAsync(watchers, evt.ContainerName, previous, token).ConfigureAwait(false);
                    break;
                }

                case ObjectEventTypeEnum.Deleted:
                case ObjectEventTypeEnum.Expired:
                    if (path == null) return;
                    // A folder whose own key was deleted lives on while keys are under it.
                    bool left = folder && await ExistsAsync(evt.ContainerName, path, token).ConfigureAwait(false);
                    if (folder && !left) ForgetUnder(evt.ContainerName, path);
                    foreach (WardenSmbWatcher watcher in watchers)
                    {
                        if (left) watcher.Modified(path, _AttributeFilter);
                        else watcher.NameChanged(path, folder, FileNotifyAction.Removed);
                    }

                    await TellGoneAsync(watchers, evt.ContainerName, path, token).ConfigureAwait(false);
                    break;

                case ObjectEventTypeEnum.MetadataUpdated:
                    if (path == null) return;
                    foreach (WardenSmbWatcher watcher in watchers) watcher.Modified(path, _AttributeFilter);
                    break;

                default:
                    if (path == null) return;
                    if (evt.Created)
                    {
                        foreach (string above in await NewFoldersAsync(evt.ContainerName, path, token).ConfigureAwait(false))
                        {
                            foreach (WardenSmbWatcher watcher in watchers) watcher.NameChanged(above, true, FileNotifyAction.Added);
                        }

                        foreach (WardenSmbWatcher watcher in watchers) watcher.NameChanged(path, folder, FileNotifyAction.Added);
                        if (folder) Know(evt.ContainerName, path);
                    }

                    if (folder) break;
                    foreach (WardenSmbWatcher watcher in watchers) watcher.Modified(path, _ContentFilter);
                    break;
            }

            WardenTelemetry.RecordBackendCall("smb_notify", "sent");
        }

        // The folders that appeared with a new name, the highest first: those that hold nothing but it.
        private async Task<List<string>> NewFoldersAsync(string container, string path, CancellationToken token)
        {
            List<string> folders = new List<string>();
            for (int slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                string folder = path.Substring(0, slash);
                if (_Folders.ContainsKey(KeyOf(container, folder))) break;
                FileResolution? found = await _Frontend.Node.ResolveAsync(container, folder, token).ConfigureAwait(false);
                if (found?.Object == null) break;
                bool alone = (await _Frontend.Node.ListAsync(container, found.Object.ObjectId, null, 2, token).ConfigureAwait(false)).Objects.Count == 1;
                Know(container, folder);
                if (!alone) break;
                folders.Insert(0, folder);
            }

            return folders;
        }

        // The folders that went with a removed name, the nearest first.
        private async Task TellGoneAsync(List<WardenSmbWatcher> watchers, string container, string path, CancellationToken token)
        {
            for (int slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                string folder = path.Substring(0, slash);
                if (await ExistsAsync(container, folder, token).ConfigureAwait(false)) return;
                _Folders.TryRemove(KeyOf(container, folder), out _);
                foreach (WardenSmbWatcher watcher in watchers) watcher.NameChanged(folder, true, FileNotifyAction.Removed);
            }
        }

        private async Task<bool> ExistsAsync(string container, string path, CancellationToken token)
        {
            try
            {
                return await _Frontend.Node.ResolveAsync(container, path, token).ConfigureAwait(false) != null;
            }
            catch (Exception ex) when (ex is PepperXException || ex is IOException)
            {
                // Not known: say nothing about it.
                return true;
            }
        }

        private void Know(string container, string folder)
        {
            if (_Folders.Count >= _MaxFolders) _Folders.Clear();
            _Folders[KeyOf(container, folder)] = true;
        }

        private void ForgetUnder(string container, string? folder)
        {
            if (folder == null) return;
            string key = KeyOf(container, folder);
            foreach (string known in _Folders.Keys)
            {
                if (known.StartsWith(key, StringComparison.Ordinal) && (known.Length == key.Length || known[key.Length] == '/')) _Folders.TryRemove(known, out _);
            }
        }

        private static string KeyOf(string container, string folder)
        {
            return container + "|" + folder;
        }

        // A key that is not UTF-8, or has a backslash, has no SMB name.
        private static bool IsName(string? key, string? keyBase64)
        {
            return !String.IsNullOrEmpty(key) && keyBase64 == null && key.IndexOf('\\') < 0;
        }

        private static string PathOf(string key)
        {
            return key.EndsWith('/') ? key.Substring(0, key.Length - 1) : key;
        }
    }
}
