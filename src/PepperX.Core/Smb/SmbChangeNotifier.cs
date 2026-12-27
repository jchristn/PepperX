namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Reports changes to the SMB clients that watch folders (CHANGE_NOTIFY, archive/FILE_PROTOCOLS_PLAN.md FP12.1), whichever protocol,
    /// share, or controller they were made through. OpenCIFS reports what a client does through a share to the other clients of
    /// that share on this controller; this class reports everything else: each event of <see cref="ObjectChangeFeed"/> becomes a
    /// change in every share whose folder the key is under.
    /// </summary>
    internal sealed class SmbChangeNotifier : IDisposable
    {
        #region Private-Members

        private const FileNotifyChangeFilter _ContentFilter = FileNotifyChangeFilter.Size | FileNotifyChangeFilter.LastWrite;
        private const FileNotifyChangeFilter _AttributeFilter = FileNotifyChangeFilter.Attributes | FileNotifyChangeFilter.LastWrite | FileNotifyChangeFilter.LastAccess;
        private readonly SmbFrontend _Frontend;
        private readonly SmbServerInternals _Internals;
        private readonly ObjectChangeFeed _Feed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start.
        /// </summary>
        /// <param name="frontend">The SMB frontend.</param>
        /// <param name="internals">Its access to the library's notifications, probed.</param>
        /// <param name="events">The controller's event bus.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="liveness">Registry that shows the feed, or null.</param>
        internal SmbChangeNotifier(SmbFrontend frontend, SmbServerInternals internals, ObjectEventBus events, LoggingModule? logging, LivenessRegistry? liveness)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            _Internals = internals ?? throw new ArgumentNullException(nameof(internals));
            _Feed = new ObjectChangeFeed(events, IsWanted, Capture, NotifyAsync, logging, liveness?.RegisterWaiting("smb.change-feed", "Tells SMB clients that watch folders of changes made elsewhere."));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop.
        /// </summary>
        public void Dispose()
        {
            _Feed.Dispose();
        }

        #endregion

        #region Private-Methods

        // Without a connection nobody watches. A key that is not UTF-8, or has a backslash, has no SMB name.
        private bool IsWanted(ObjectEvent evt)
        {
            if (_Frontend.ActiveConnectionCount == 0 || evt.ContainerId.Length == 0) return false;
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
                    return false;
            }
            if (!IsName(evt.Key, evt.KeyBase64) && !IsName(evt.PreviousKey, evt.PreviousKeyBase64)) return false;
            foreach (SmbFileSystem fileSystem in _Frontend.FileSystems)
            {
                if (String.Equals(fileSystem.SharedStateVolumeId, evt.ContainerId, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool IsName(string? key, string? keyBase64)
        {
            return !String.IsNullOrEmpty(key) && keyBase64 == null && key.IndexOf('\\') < 0;
        }

        // Memory mode tells new folders by what they hold, so it must be asked before more is written to them.
        private object? Capture(ObjectEvent evt)
        {
            INamespaceMethods? names = _Frontend.Db.Namespace;
            if (names == null || names.RenamesInPlace || !IsCreated(evt)) return null;
            return names.CountNewFoldersAsync(evt.ContainerId, PathOf(evt.Key), CancellationToken.None);
        }

        private static bool IsCreated(ObjectEvent evt)
        {
            return evt.Created && evt.Reason != ObjectEvent.FolderKept && (evt.EventType == ObjectEventTypeEnum.Written || evt.EventType == ObjectEventTypeEnum.Modified);
        }

        private async Task NotifyAsync(ObjectChange change, CancellationToken token)
        {
            ObjectEvent evt = change.Event;
            INamespaceMethods? names = _Frontend.Db.Namespace;
            if (names == null) return;
            List<string>? appeared = null;
            List<string>? gone = null;
            bool? folderLeft = null;
            foreach (SmbFileSystem fileSystem in _Frontend.FileSystems)
            {
                if (fileSystem.Revoked || !String.Equals(fileSystem.SharedStateVolumeId, evt.ContainerId, StringComparison.Ordinal)) continue;
                // The clients of the share the change was made through have heard of it from OpenCIFS, except of folders that went with
                // their last name, which OpenCIFS does not know of.
                bool own = change.SmbShareId != null && String.Equals(change.SmbShareId, fileSystem.Share.Id, StringComparison.Ordinal);
                bool removes = evt.EventType == ObjectEventTypeEnum.Deleted || evt.EventType == ObjectEventTypeEnum.Expired || evt.EventType == ObjectEventTypeEnum.Renamed;
                if (own && !removes) continue;
                if (removes) gone ??= await GoneFoldersAsync(names, evt.ContainerId, PathOf(evt.PreviousKey ?? evt.Key), token).ConfigureAwait(false);
                if (own && gone!.Count == 0) continue;
                string? prefix = await fileSystem.FolderPathAsync(token).ConfigureAwait(false);
                if (prefix == null) continue;
                string? path = IsName(evt.Key, evt.KeyBase64) ? SharePath(fileSystem.Share.Name, prefix, PathOf(evt.Key)) : null;
                bool folder = evt.Key.EndsWith('/');
                bool told = true;

                if (own)
                {
                    foreach (string above in gone!) TellFolder(fileSystem, prefix, above, FileNotifyAction.Removed);
                    continue;
                }

                switch (evt.EventType)
                {
                    case ObjectEventTypeEnum.Renamed:
                        bool wasFolder = evt.PreviousKey != null && evt.PreviousKey.EndsWith('/');
                        string? previous = IsName(evt.PreviousKey, evt.PreviousKeyBase64) ? SharePath(fileSystem.Share.Name, prefix, PathOf(evt.PreviousKey!)) : null;
                        if (path != null && previous != null) _Internals.Renamed(previous, path, folder, !fileSystem.Capabilities.IsCaseSensitive);
                        else if (previous != null) _Internals.NameChanged(previous, wasFolder, FileNotifyAction.Removed);
                        else if (path != null) _Internals.NameChanged(path, folder, FileNotifyAction.Added);
                        else told = false;
                        foreach (string above in gone!) TellFolder(fileSystem, prefix, above, FileNotifyAction.Removed);
                        break;

                    case ObjectEventTypeEnum.Deleted:
                    case ObjectEventTypeEnum.Expired:
                        if (path == null)
                        {
                            told = false;
                            break;
                        }
                        // A folder whose own key was deleted lives on while keys are under it.
                        if (folder) folderLeft ??= await names.LookupAsync(evt.ContainerId, PathOf(evt.Key), token).ConfigureAwait(false) != null;
                        if (folderLeft == true) _Internals.Modified(path, _AttributeFilter);
                        else _Internals.NameChanged(path, folder, FileNotifyAction.Removed);
                        foreach (string above in gone!) TellFolder(fileSystem, prefix, above, FileNotifyAction.Removed);
                        break;

                    case ObjectEventTypeEnum.MetadataUpdated:
                        if (path != null) _Internals.Modified(path, _AttributeFilter);
                        else told = false;
                        break;

                    default:
                        if (path == null)
                        {
                            told = false;
                            break;
                        }
                        // A folder its clients see already got a key: nothing appeared.
                        if (evt.Reason == ObjectEvent.FolderKept)
                        {
                            told = false;
                            break;
                        }
                        if (IsCreated(evt))
                        {
                            appeared ??= await NewFoldersAsync(names, change, token).ConfigureAwait(false);
                            foreach (string above in appeared) TellFolder(fileSystem, prefix, above, FileNotifyAction.Added);
                            _Internals.NameChanged(path, folder, FileNotifyAction.Added);
                        }
                        if (!folder) _Internals.Modified(path, _ContentFilter);
                        break;
                }
                if (told) FileDataTelemetry.RecordSmbNotification();
            }
        }

        private void TellFolder(SmbFileSystem fileSystem, string prefix, string folder, FileNotifyAction action)
        {
            string? path = SharePath(fileSystem.Share.Name, prefix, folder);
            if (path != null) _Internals.NameChanged(path, true, action);
        }

        // The folders that appeared with a new name, the highest first.
        private static async Task<List<string>> NewFoldersAsync(INamespaceMethods names, ObjectChange change, CancellationToken token)
        {
            List<string> folders = new List<string>();
            string path = PathOf(change.Event.Key);
            if (path.IndexOf('/') < 0) return folders;
            int count = change.Captured is Task<int> captured
                ? await captured.ConfigureAwait(false)
                : await names.CountNewFoldersAsync(change.Event.ContainerId, path, token).ConfigureAwait(false);
            for (int slash = path.LastIndexOf('/'); count > 0 && slash > 0; slash = path.LastIndexOf('/', slash - 1), count--) folders.Insert(0, path.Substring(0, slash));
            return folders;
        }

        // The folders that went with a removed name, the nearest first.
        private static async Task<List<string>> GoneFoldersAsync(INamespaceMethods names, string containerId, string path, CancellationToken token)
        {
            List<string> folders = new List<string>();
            for (int slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                string folder = path.Substring(0, slash);
                if (await names.LookupAsync(containerId, folder, token).ConfigureAwait(false) != null) break;
                folders.Add(folder);
            }
            return folders;
        }

        private static string PathOf(string key)
        {
            return key.EndsWith('/') ? key.Substring(0, key.Length - 1) : key;
        }

        // A container path as OpenCIFS names it (\share\folder\name), or null when it is not under the shared folder.
        private static string? SharePath(string share, string prefix, string path)
        {
            if (prefix.Length > 0)
            {
                if (path.Length <= prefix.Length + 1 || path[prefix.Length] != '/' || !path.StartsWith(prefix, StringComparison.Ordinal)) return null;
                path = path.Substring(prefix.Length + 1);
            }
            return path.Length == 0 ? null : "\\" + share + "\\" + path.Replace('/', '\\');
        }

        #endregion
    }
}
