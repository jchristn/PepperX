namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Win32.SafeHandles;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Telemetry;

    /// <summary>
    /// A directory on a disk: <c>volume.json</c>, <c>shards/{xx}/{extentId}.{index}.{generation}.pxs</c>, and <c>tmp/</c>.
    /// </summary>
    internal sealed class DiskShardVolume : IShardVolume
    {
        internal const string LabelFile = "volume.json";

        public string VolumeId => Label.VolumeId;

        public string Path { get; }

        public VolumeHealthEnum Health => _State;

        public string? HealthReason => _HealthReason;

        public long ErrorCount => Interlocked.Read(ref _ErrorCount);

        internal VolumeLabel Label { get; private set; }

        public long CapacityBytes => SpaceOf(drive => drive.TotalSize);

        public long FreeBytes => Math.Max(0, SpaceOf(drive => drive.AvailableFreeSpace) - ReservedBytes);

        public long ReservedBytes { get; }

        private const int _FlushParallelism = 16;
        private readonly string _Shards;
        private readonly string _Temp;
        private readonly FileStream _Lock;
        // Directories whose own entry this process has flushed.
        private readonly ConcurrentDictionary<string, byte> _Durable = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private volatile VolumeHealthEnum _State = VolumeHealthEnum.Healthy;
        private volatile string? _HealthReason = null;
        private volatile bool _IsGone = false;
        private readonly object _HealthLock = new object();
        private long _ErrorCount = 0;

        private DiskShardVolume(string path, long reservedBytes, VolumeLabel label, FileStream held)
        {
            Path = path;
            Label = label;
            ReservedBytes = reservedBytes;
            _Lock = held;
            _Shards = System.IO.Path.Combine(path, "shards");
            _Temp = System.IO.Path.Combine(path, "tmp");
        }

        /// <summary>
        /// Read the label of a path, or null when it has none.
        /// </summary>
        internal static VolumeLabel? ReadLabel(string path)
        {
            string file = System.IO.Path.Combine(path, LabelFile);
            if (!File.Exists(file)) return null;
            VolumeLabel label = StorageNodeJson.Deserialize<VolumeLabel>(File.ReadAllBytes(file));
            if (label.FormatVersion != StorageNodeConstants.FormatVersion) throw new InvalidDataException("The volume at " + path + " has format version " + label.FormatVersion + ", and this version reads " + StorageNodeConstants.FormatVersion + ".");
            if (String.IsNullOrEmpty(label.StorageNodeId) || String.IsNullOrEmpty(label.VolumeId)) throw new InvalidDataException("The volume label at " + file + " names no storage node or volume.");
            return label;
        }

        /// <summary>
        /// Open a volume, and write its label when it is new or the node's volumes have changed.
        /// </summary>
        /// <exception cref="InvalidOperationException">Another process has the volume open.</exception>
        internal static DiskShardVolume Open(string path, long reservedBytes, VolumeLabel label)
        {
            Directory.CreateDirectory(path);
            FileStream held;
            try
            {
                held = new FileStream(System.IO.Path.Combine(path, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e)
            {
                throw new InvalidOperationException("Volume '" + path + "' is in use by another process. One storage node, or one in-process controller, may open a volume at a time. (" + e.Message + ")", e);
            }
            DiskShardVolume volume = new DiskShardVolume(path, reservedBytes, label, held);
            try
            {
                volume.EnsureDirectory(volume._Shards);
                volume.EnsureDirectory(volume._Temp);
                foreach (string stale in Directory.EnumerateFiles(volume._Temp)) File.Delete(stale);
                volume.SaveLabel(label);
                return volume;
            }
            catch (Exception)
            {
                held.Dispose();
                throw;
            }
        }

        internal void SaveLabel(VolumeLabel label)
        {
            string target = System.IO.Path.Combine(Path, LabelFile);
            string temp = target + ".tmp";
            using (FileStream file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, label, StorageNodeJson.Indented);
                file.Flush(true);
            }
            File.Move(temp, target, true);
            DirectorySync.Flush(Path);
            Label = label;
        }

        public IEnumerable<ShardInventoryEntry> Scan(CancellationToken token)
        {
            foreach (FileInfo file in new DirectoryInfo(_Shards).EnumerateFiles("*" + StorageNodeConstants.ShardExtension, SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                ShardId? id = ShardId.TryParse(System.IO.Path.GetFileNameWithoutExtension(file.Name));
                if (id == null) continue;
                yield return new ShardInventoryEntry { ExtentId = id.ExtentId, ShardIndex = id.Index, Generation = id.Generation, VolumeId = VolumeId, FileSizeBytes = file.Length, LastWriteUtc = file.LastWriteTimeUtc };
            }
        }

        public IShardWriter Create(ShardHead head, bool deferFlush, Action<ShardInventoryEntry> published, Action<bool> ended)
        {
            ShardId id = head.ToId();
            return new DiskShardWriter(this, head, System.IO.Path.Combine(_Temp, id + "." + Guid.NewGuid().ToString("N") + ".tmp"), FileOf(id), deferFlush, published, ended);
        }

        public ShardContent? Open(ShardId id, Func<int, long> offsetOf, Func<int, long> countOf)
        {
            SafeFileHandle file;
            try
            {
                file = File.OpenHandle(FileOf(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
            {
                return null;
            }
            try
            {
                ShardFile shard = ShardFile.Read(file, id.ToString(), VolumeId);
                long body = shard.Description.BodyBytes;
                long offset = offsetOf(shard.Description.Head.ChunkBytes);
                long count = countOf(shard.Description.Head.ChunkBytes);
                if (offset > body) throw new StorageNodeException(StorageNodeErrorEnum.RangeNotSatisfiable, "The range starts at " + offset + ", and shard " + id + " has " + body + " bytes.");
                long window = count < 0 ? body - offset : Math.Min(count, body - offset);
                int chunkBytes = shard.Description.Head.ChunkBytes;
                return new ShardContent(shard.Description, new VerifiedBodyStream(new FileChunkSource(file, shard.BodyOffset, chunkBytes, id.ToString()), shard.Crcs, chunkBytes, body, offset, window, id.ToString()));
            }
            catch (Exception)
            {
                file.Dispose();
                throw;
            }
        }

        public async Task FlushAsync(IReadOnlyList<ShardId> ids, Action<ShardId, Exception?> done, CancellationToken token)
        {
            ConcurrentDictionary<string, ConcurrentQueue<ShardId>> directories = new ConcurrentDictionary<string, ConcurrentQueue<ShardId>>(StringComparer.Ordinal);
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _FlushParallelism, CancellationToken = token };
            await Parallel.ForEachAsync(ids, options, async (id, ct) =>
            {
                string path = FileOf(id);
                try
                {
                    await FlushThreads.RunAsync(() => FlushFile(path)).ConfigureAwait(false);
                    directories.GetOrAdd(System.IO.Path.GetDirectoryName(path)!, _ => new ConcurrentQueue<ShardId>()).Enqueue(id);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    done(id, e);
                }
            }).ConfigureAwait(false);
            await Parallel.ForEachAsync(directories, options, async (directory, ct) =>
            {
                Exception? error = null;
                try
                {
                    await FlushThreads.RunAsync(() => DirectorySync.Flush(directory.Key)).ConfigureAwait(false);
                }
                catch (IOException e)
                {
                    error = e;
                }
                foreach (ShardId id in directory.Value) done(id, error);
            }).ConfigureAwait(false);
        }

        public bool Delete(ShardId id)
        {
            string path = FileOf(id);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }

        public void CountError(string reason, bool isWriteError)
        {
            Interlocked.Increment(ref _ErrorCount);
            if (!isWriteError) return;
            lock (_HealthLock)
            {
                if (_State != VolumeHealthEnum.Healthy) return;
                _HealthReason = reason;
                _State = VolumeHealthEnum.ReadOnly;
            }
        }

        public bool CheckPresence()
        {
            string? reason = null;
            try
            {
                // Where a disk was mounted an empty directory can remain, which is a place on another disk.
                VolumeLabel? found = ReadLabel(Path);
                if (found == null) reason = "Its " + LabelFile + " is gone.";
                else if (found.VolumeId != VolumeId) reason = "Volume " + found.VolumeId + " is there instead.";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is JsonException)
            {
                reason = e.Message;
            }
            lock (_HealthLock)
            {
                if (reason != null)
                {
                    _HealthReason = "The disk at " + Path + " is gone or cannot be read. " + reason + " Mount it again, or replace it and restart the storage node.";
                    _State = VolumeHealthEnum.Failed;
                    _IsGone = true;
                }
                else if (_IsGone)
                {
                    _HealthReason = null;
                    _State = VolumeHealthEnum.Healthy;
                    _IsGone = false;
                    _Durable.Clear();
                }
            }
            return reason == null;
        }

        public void Dispose()
        {
            _Lock.Dispose();
        }

        internal void EnsureDirectory(string path)
        {
            if (_Durable.ContainsKey(path)) return;
            Directory.CreateDirectory(path);
            DirectorySync.Flush(System.IO.Path.GetDirectoryName(path)!);
            _Durable[path] = 0;
        }

        private string FileOf(ShardId id)
        {
            uint hash = 0;
            foreach (char c in id.ExtentId) hash = System.Numerics.BitOperations.Crc32C(hash, (byte)c);
            return System.IO.Path.Combine(_Shards, (hash & 0xFF).ToString("x2"), id + StorageNodeConstants.ShardExtension);
        }

        private long SpaceOf(Func<DriveInfo, long> read)
        {
            if (_IsGone) return 0;
            try
            {
                // The path itself, not its root: a volume is usually a mount point.
                return read(new DriveInfo(Path));
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException)
            {
                return 0;
            }
        }

        private static void FlushFile(string path)
        {
            using (SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                long started = Stopwatch.GetTimestamp();
                RandomAccess.FlushToDisk(file);
                StorageNodeTelemetry.FlushDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds);
            }
        }
    }
}
