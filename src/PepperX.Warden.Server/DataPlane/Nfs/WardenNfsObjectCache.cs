namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// The objects the NFS frontend last read from the nodes. An object leaves the cache when this replica changes it, when a
    /// node's event says that anyone changed it (<see cref="Apply"/>, FP12.2), or when the reader finds it too old. A read that
    /// was on its way when its object changed is not kept. Thread-safe.
    /// </summary>
    public sealed class WardenNfsObjectCache : IDisposable
    {
        /// <summary>
        /// The longest a folder stays cached after a name in it changed, in milliseconds: twice the time between flushes. A node
        /// moves the times of a folder a moment after an object protocol changed a name in it, so dropping the folder with the
        /// event alone would let the old times back in.
        /// </summary>
        public const int FolderDelayMs = _FlushMs * 2;

        private static readonly HashSet<string> _None = new HashSet<string>(StringComparer.Ordinal);
        private const string _Cache = "nfs_attributes";
        private const int _FlushMs = 150;
        private const int _MaxObjects = 262144;
        private const int _MaxDropped = 65536;
        private const int _MaxFolders = 16384;
        private const long _DroppedKeepMs = 120000;
        private const long _PruneEveryMs = 5000;
        private readonly ConcurrentDictionary<string, WardenNfsCachedObject> _Objects = new ConcurrentDictionary<string, WardenNfsCachedObject>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Paths = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Dropped = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _Containers = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly Action<string, long>? _OnDropped;
        private readonly object _FolderLock = new object();
        private readonly object _PutLock = new object();
        private readonly Timer _Timer;
        private HashSet<string> _Folders = new HashSet<string>(StringComparer.Ordinal);
        private HashSet<string> _LastFolders = _None;
        private long _FloorMs = -1;
        private long _PrunedMs = Environment.TickCount64;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="onDropped">Called with the container and object ID of an object an event dropped, or null.</param>
        public WardenNfsObjectCache(Action<string, long>? onDropped = null)
        {
            _OnDropped = onDropped;
            _Timer = new Timer(_ => Flush(), null, _FlushMs, _FlushMs);
        }

        /// <summary>
        /// Start reading from the node: what <see cref="Put"/> needs to know.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="backendName">The container's name on the nodes, which events carry.</param>
        /// <returns>The time to give to <see cref="Put"/>.</returns>
        public long Begin(string containerId, string backendName)
        {
            if (!_Containers.TryGetValue(backendName, out string? known) || !String.Equals(known, containerId, StringComparison.Ordinal)) _Containers[backendName] = containerId;
            return Environment.TickCount64;
        }

        /// <summary>
        /// A cached object no older than <paramref name="maxAgeMs"/>, or null.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="objectId">Object ID; 0 for the root folder.</param>
        /// <param name="maxAgeMs">Age in milliseconds.</param>
        /// <returns>The object, or null.</returns>
        public FileObject? Get(string containerId, long objectId, int maxAgeMs)
        {
            return _Objects.TryGetValue(IdKey(containerId, objectId), out WardenNfsCachedObject? cached) && Environment.TickCount64 - cached.ReadMs < maxAgeMs ? cached.Object : null;
        }

        /// <summary>
        /// Keep an object a node answered, unless it was dropped since its read began, or something newer was kept since: a read
        /// that overlaps a write may have the size from before it.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="objectId">Object ID; 0 for the root folder.</param>
        /// <param name="obj">The object.</param>
        /// <param name="startedMs">What <see cref="Begin"/> answered before the read.</param>
        public void Put(string containerId, long objectId, FileObject obj, long startedMs)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (_Objects.Count >= _MaxObjects) Clear();
            string id = IdKey(containerId, objectId);
            string path = PathKey(containerId, obj.Path);
            if (IsDropped(id, path, startedMs)) return;
            lock (_PutLock)
            {
                if (_Objects.TryGetValue(id, out WardenNfsCachedObject? kept) && kept.KeptMs >= startedMs) return;
                _Objects[id] = new WardenNfsCachedObject(obj, startedMs, Environment.TickCount64);
            }

            _Paths[path] = objectId;
            // An event that came between the check and the insert.
            if (IsDropped(id, path, startedMs)) _Objects.TryRemove(id, out _);
        }

        /// <summary>
        /// Keep a file as a write through this Warden left it. The node sends no event for a write it only buffers, so nothing
        /// else corrects a wrong size here. Writes only make a file larger: of two at once, the larger size counts. When the file
        /// was dropped since the write began, for a truncation or an event, what is kept now may lack the write, so it goes too.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="obj">The file after the write. Its size grows to the kept one when the two overlapped.</param>
        /// <param name="startedMs">What <see cref="Begin"/> answered before the write.</param>
        public void PutWritten(string containerId, long objectId, FileObject obj, long startedMs)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (_Objects.Count >= _MaxObjects) Clear();
            string id = IdKey(containerId, objectId);
            string path = PathKey(containerId, obj.Path);
            lock (_PutLock)
            {
                if (_Objects.TryGetValue(id, out WardenNfsCachedObject? kept) && kept.KeptMs >= startedMs) obj.SizeBytes = Math.Max(obj.SizeBytes, kept.Object.SizeBytes);
                _Objects[id] = new WardenNfsCachedObject(obj, startedMs, Environment.TickCount64);
            }

            _Paths[path] = objectId;
            if (IsDropped(id, path, startedMs)) Forget(containerId, objectId);
        }

        /// <summary>
        /// Drop an object, and do not keep what is being read or written of it now.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="objectId">Object ID; 0 for the root folder.</param>
        public void Forget(string containerId, long objectId)
        {
            string id = IdKey(containerId, objectId);
            Drop(id);
            _Objects.TryRemove(id, out _);
        }

        /// <summary>
        /// Drop every object of a container: after a folder moved, the paths of everything below it changed.
        /// </summary>
        /// <param name="containerId">Frontend container ID.</param>
        public void ForgetContainer(string containerId)
        {
            string prefix = containerId + ":";
            foreach (KeyValuePair<string, WardenNfsCachedObject> pair in _Objects)
            {
                if (pair.Key.StartsWith(prefix, StringComparison.Ordinal)) _Objects.TryRemove(pair.Key, out _);
            }
        }

        /// <summary>
        /// Drop everything, including what is being read now.
        /// </summary>
        public void Clear()
        {
            Volatile.Write(ref _FloorMs, Environment.TickCount64);
            _Objects.Clear();
            _Paths.Clear();
            _Dropped.Clear();
        }

        /// <summary>
        /// Drop what a node's event says has changed: the object at once, and the folders whose names changed within
        /// <see cref="FolderDelayMs"/>.
        /// </summary>
        /// <param name="evt">The event.</param>
        public void Apply(ObjectEvent evt)
        {
            ArgumentNullException.ThrowIfNull(evt);
            if (!_Containers.TryGetValue(evt.ContainerName ?? String.Empty, out string? containerId)) return;
            bool names = false;
            switch (evt.EventType)
            {
                case ObjectEventTypeEnum.Written:
                case ObjectEventTypeEnum.Modified:
                    names = evt.Created;
                    break;
                case ObjectEventTypeEnum.MetadataUpdated:
                    break;
                case ObjectEventTypeEnum.Deleted:
                case ObjectEventTypeEnum.Expired:
                    names = true;
                    break;
                case ObjectEventTypeEnum.Renamed:
                    names = true;
                    if (evt.Key != null && evt.Key.EndsWith('/'))
                    {
                        // Reads on their way have the old paths too.
                        Clear();
                    }

                    break;
                default:
                    return;
            }

            WardenTelemetry.RecordCacheEvent(_Cache, "invalidated");
            if (evt.ObjectId.HasValue)
            {
                string id = IdKey(containerId, evt.ObjectId.Value);
                Drop(id);
                _Objects.TryRemove(id, out _);
                _OnDropped?.Invoke(containerId, evt.ObjectId.Value);
            }

            Changed(containerId, evt.Key, names);
            Changed(containerId, evt.PreviousKey, names);
        }

        /// <summary>
        /// Stop.
        /// </summary>
        public void Dispose()
        {
            _Timer.Dispose();
        }

        private static string IdKey(string containerId, long objectId)
        {
            return containerId + ":" + Math.Max(0, objectId).ToString(CultureInfo.InvariantCulture);
        }

        private static string PathKey(string containerId, string? path)
        {
            return containerId + "/" + (path ?? String.Empty);
        }

        private void Changed(string containerId, string? key, bool names)
        {
            if (String.IsNullOrEmpty(key)) return;
            string path = key.EndsWith('/') ? key.Substring(0, key.Length - 1) : key;
            DropPath(containerId, path);
            if (!names) return;
            lock (_FolderLock)
            {
                // The folders above may have appeared or gone with the name, so each of them may have changed.
                for (int slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
                {
                    if (!_Folders.Add(PathKey(containerId, path.Substring(0, slash)))) return;
                }

                _Folders.Add(PathKey(containerId, String.Empty));
                if (_Folders.Count < _MaxFolders) return;
                _Folders.Clear();
            }

            Clear();
        }

        private void DropPath(string containerId, string path)
        {
            DropPathKey(PathKey(containerId, path), containerId);
        }

        private void DropPathKey(string key, string containerId)
        {
            Drop(key);
            if (!_Paths.TryRemove(key, out long objectId)) return;
            _Objects.TryRemove(IdKey(containerId, objectId), out _);
            _OnDropped?.Invoke(containerId, objectId);
        }

        private void Drop(string key)
        {
            if (_Dropped.Count >= _MaxDropped) Clear();
            _Dropped[key] = Environment.TickCount64;
        }

        private bool IsDropped(string id, string path, long startedMs)
        {
            return startedMs <= Volatile.Read(ref _FloorMs)
                || (_Dropped.TryGetValue(id, out long byId) && byId >= startedMs)
                || (_Dropped.TryGetValue(path, out long byPath) && byPath >= startedMs);
        }

        // Each folder is dropped at the next two flushes: the second comes at least _FlushMs after the change.
        private void Flush()
        {
            HashSet<string> current;
            HashSet<string> last;
            lock (_FolderLock)
            {
                current = _Folders;
                last = _LastFolders;
                if (current.Count > 0) _Folders = new HashSet<string>(StringComparer.Ordinal);
                else current = _None;
                _LastFolders = current;
            }

            foreach (string key in last) DropPathKey(key, key.Substring(0, key.IndexOf('/')));
            foreach (string key in current) DropPathKey(key, key.Substring(0, key.IndexOf('/')));

            long now = Environment.TickCount64;
            if (now - _PrunedMs < _PruneEveryMs) return;
            _PrunedMs = now;
            foreach (KeyValuePair<string, long> pair in _Dropped)
            {
                if (now - pair.Value > _DroppedKeepMs) _Dropped.TryRemove(pair);
            }
        }
    }
}
