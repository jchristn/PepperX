namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Jobs;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Moves the modification and change times of a folder when the object protocols (S3, REST, RESP, WebSockets, MCP) add or
    /// remove a name in it (archive/FILE_PROTOCOLS_PLAN.md FP12.2). NFS clients compare a folder's change attribute, and SMB clients its
    /// times, to decide whether a cached listing still holds. The filesystem operations move the times themselves, before they
    /// answer; here it happens within <see cref="FlushInterval"/> after the change, once per folder however many names changed,
    /// so that writing many objects to one folder does not write its row as often. Thread-safe.
    /// </summary>
    internal sealed class FolderTimeService : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// The longest a changed folder waits before its times move.
        /// </summary>
        internal static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);

        /// <summary>
        /// Folders that may wait at once; past it a change is dropped and counted (<c>pepperx.events.dropped</c>).
        /// </summary>
        internal const int MaxPending = 262144;

        #endregion

        #region Private-Members

        private const string _Header = "[FolderTimeService] ";
        private const int _BatchFolders = 500;
        private const int _Attempts = 3;
        private readonly ObjectEventBus _Events;
        private readonly INamespaceMethods _Names;
        private readonly LoggingModule? _Logging;
        private readonly Action<ObjectEvent> _Observer;
        private readonly object _Lock = new object();
        private readonly SemaphoreSlim _Signal = new SemaphoreSlim(0, 1);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly LivenessHandle? _Live;
        private readonly Task _Pump;
        private Dictionary<string, HashSet<string>> _Pending = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private int _PendingCount = 0;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start.
        /// </summary>
        /// <param name="events">The controller's event bus.</param>
        /// <param name="names">Namespace methods of the metadata driver.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="liveness">Registry that shows the loop, or null.</param>
        internal FolderTimeService(ObjectEventBus events, INamespaceMethods names, LoggingModule? logging = null, LivenessRegistry? liveness = null)
        {
            _Events = events ?? throw new ArgumentNullException(nameof(events));
            _Names = names ?? throw new ArgumentNullException(nameof(names));
            _Logging = logging;
            _Observer = Observe;
            _Events.AddObserver(_Observer);
            _Live = liveness?.RegisterWaiting("files.folder-times", "Moves the times of folders whose names the object protocols change.");
            _Pump = Task.Run(() => PumpAsync(_Stop.Token));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop, after the folders that wait now.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Events.RemoveObserver(_Observer);
            _Stop.Cancel();
            try
            {
                _Pump.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
            }
            _Live?.Dispose();
            _Stop.Dispose();
            _Signal.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether an event adds a name to a folder or takes one away.
        /// </summary>
        /// <param name="evt">Event.</param>
        /// <returns>True when it does.</returns>
        internal static bool ChangesNames(ObjectEvent evt)
        {
            switch (evt.EventType)
            {
                case ObjectEventTypeEnum.Written:
                case ObjectEventTypeEnum.Modified:
                    return evt.Created && evt.Reason != ObjectEvent.FolderKept;
                case ObjectEventTypeEnum.Deleted:
                case ObjectEventTypeEnum.Expired:
                case ObjectEventTypeEnum.Renamed:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The folder a key's name is in: empty for the root.
        /// </summary>
        /// <param name="key">Key; a folder's ends in '/'.</param>
        /// <returns>Path without a trailing slash.</returns>
        internal static string FolderOf(string key)
        {
            int end = key.EndsWith('/') ? key.Length - 1 : key.Length;
            int slash = end <= 0 ? -1 : key.LastIndexOf('/', end - 1);
            return slash <= 0 ? String.Empty : key.Substring(0, slash);
        }

        #endregion

        #region Private-Methods

        private void Observe(ObjectEvent evt)
        {
            if (ChangeOrigin.MovesFolderTimes || evt.ContainerId.Length == 0 || evt.Key.Length == 0 || !ChangesNames(evt)) return;
            bool added = Add(evt.ContainerId, FolderOf(evt.Key));
            if (evt.PreviousKey != null) added |= Add(evt.ContainerId, FolderOf(evt.PreviousKey));
            if (!added) return;
            try
            {
                if (_Signal.CurrentCount == 0) _Signal.Release();
            }
            catch (Exception ex) when (ex is SemaphoreFullException || ex is ObjectDisposedException)
            {
            }
        }

        private bool Add(string containerId, string folder)
        {
            lock (_Lock)
            {
                if (_PendingCount >= MaxPending)
                {
                    PepperXTelemetry.EventDropped("folder_times_full");
                    return false;
                }
                if (!_Pending.TryGetValue(containerId, out HashSet<string>? folders))
                {
                    folders = new HashSet<string>(StringComparer.Ordinal);
                    _Pending[containerId] = folders;
                }
                if (!folders.Add(folder)) return false;
                _PendingCount++;
                return true;
            }
        }

        private async Task PumpAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Signal.WaitAsync(token).ConfigureAwait(false);
                    await Task.Delay(FlushInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                await FlushAsync().ConfigureAwait(false);
            }
        }

        private async Task FlushAsync()
        {
            Dictionary<string, HashSet<string>> pending;
            lock (_Lock)
            {
                if (_PendingCount == 0) return;
                pending = _Pending;
                _Pending = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                _PendingCount = 0;
            }
            foreach (KeyValuePair<string, HashSet<string>> pair in pending)
            {
                List<string> folders = new List<string>(pair.Value);
                for (int i = 0; i < folders.Count; i += _BatchFolders)
                    await TouchAsync(pair.Key, folders.GetRange(i, Math.Min(_BatchFolders, folders.Count - i))).ConfigureAwait(false);
            }
        }

        private async Task TouchAsync(string containerId, List<string> folders)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await _Names.TouchFoldersAsync(containerId, folders, true, DateTime.UtcNow, CancellationToken.None).ConfigureAwait(false);
                    FileDataTelemetry.RecordFolderTimes(folders.Count);
                    _Live?.Tick();
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (attempt < _Attempts) continue;
                    PepperXTelemetry.EventDropped("folder_times_failed");
                    _Live?.Fail(ex.Message);
                    _Logging?.Debug(_Header + "folder times were not moved: " + ex.GetType().Name + ": " + ex.Message);
                    return;
                }
            }
        }

        #endregion
    }
}
