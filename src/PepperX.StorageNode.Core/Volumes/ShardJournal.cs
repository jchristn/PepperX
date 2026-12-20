namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Journal of a volume for small shards. A small shard is written to its own file as always, but the file is not flushed. Its bytes also go to the journal, one flush of which
    /// answers for every shard that waits. The files reach the disk later, all at once.
    /// <para>What makes that as safe as a flush of each file:</para>
    /// <list type="bullet">
    /// <item><description>Nobody is told of a shard before the flush of the journal that has it returned.</description></item>
    /// <item><description>There are two files. One is emptied only after a flush of the whole file system, which the kernel answers with an error when any write failed, and while the other
    /// one takes new shards. When neither has room, the file of the shard is flushed as without a journal.</description></item>
    /// <item><description>When the volume is opened, every shard in the journal is written again and flushed, before anything else happens.</description></item>
    /// <item><description>After a failed flush the journal is not used or emptied any more, and the volume is read-only.</description></item>
    /// </list>
    /// </summary>
    internal sealed class ShardJournal : IDisposable
    {
        /// <summary>
        /// Largest file that goes through the journal.
        /// </summary>
        internal const int MaxImageBytes = 131072;

        /// <summary>
        /// Directory in the volume.
        /// </summary>
        internal const string DirectoryName = "journal";

        private const int _MaxPendingBytes = 16777216;
        private const int _MaxBatchBytes = 4194304;
        private static readonly Version _SyncfsReportsErrors = new Version(5, 8);
        private static readonly TimeSpan _QuietTimeout = TimeSpan.FromSeconds(10);
        private readonly DiskShardVolume _Volume;
        private readonly JournalOptions _Options;
        private readonly string _Directory;
        private readonly object _Lock = new object();
        private readonly Dictionary<ShardId, JournalTicket> _Live = new Dictionary<ShardId, JournalTicket>();
        private readonly List<JournalTicket> _Kept = new List<JournalTicket>();
        private List<JournalTicket> _Pending = new List<JournalTicket>();
        private long _PendingBytes = 0;
        private JournalSegment? _Active = null;
        private JournalSegment? _Free = null;
        private JournalSegment? _Emptying = null;
        private Task _Writing = Task.CompletedTask;
        private Task _Checkpoint = Task.CompletedTask;
        private Task _Preparing = Task.CompletedTask;
        private bool _IsWriting = false;
        private bool _IsStopped = false;
        private bool _IsFailed = false;
        private long _Epoch = 0;
        private long _Sequence = 0;
        private int _SmallWrites = 0;
        private int _FileSystem = -1;

        /// <summary>
        /// Instantiate the journal of a volume. <see cref="Recover"/> comes first.
        /// </summary>
        /// <param name="volume">Volume.</param>
        /// <param name="options">Options.</param>
        internal ShardJournal(DiskShardVolume volume, JournalOptions options)
        {
            _Volume = volume;
            _Options = options;
            _Directory = Path.Combine(volume.Path, DirectoryName);
        }

        /// <summary>
        /// Shards whose file may not be on the disk yet.
        /// </summary>
        internal List<ShardId> Unsettled
        {
            get
            {
                lock (_Lock) return _Live.Keys.ToList();
            }
        }

        /// <summary>
        /// Whether the journal takes shards.
        /// </summary>
        internal bool IsActive
        {
            get
            {
                lock (_Lock) return _Active != null && !_IsStopped;
            }
        }

        /// <summary>
        /// Whether a volume can have a journal: the system must say whether all of a file system reached the disk. <c>syncfs</c> does since Linux 5.8, on file systems of which that is
        /// known. Network and overlay file systems are not among them.
        /// </summary>
        /// <param name="path">Directory of the volume.</param>
        /// <returns>True when it can.</returns>
        internal static bool IsSupported(string path)
        {
            if (!OperatingSystem.IsLinux() || Environment.OSVersion.Version < _SyncfsReportsErrors) return false;
            try
            {
                string format = new DriveInfo(path).DriveFormat;
                return format.StartsWith("ext", StringComparison.Ordinal) || format == "xfs" || format == "btrfs";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Write every shard that is in the journal to its file again, flush it, and empty the journal. The files that are there do not count: what was not flushed may be in memory
        /// only, also when a read of it succeeds.
        /// </summary>
        /// <returns>Shards written, or -1 when a part of the journal could not be read.</returns>
        /// <exception cref="IOException">A shard could not be written. The journal stays as it is.</exception>
        internal int Recover()
        {
            if (!Directory.Exists(_Directory)) return 0;
            SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>> batches = new SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>>();
            bool isDamaged = false;
            foreach (int index in new int[] { 0, 1 })
            {
                string path = FileOf(index);
                if (!File.Exists(path)) continue;
                _Epoch = Math.Max(_Epoch, JournalFormat.Read(File.ReadAllBytes(path), batches, out bool isGap));
                isDamaged |= isGap;
            }
            Dictionary<ShardId, byte[]> shards = new Dictionary<ShardId, byte[]>();
            foreach (KeyValuePair<ShardId, byte[]?> record in batches.Values.SelectMany(batch => batch))
            {
                // A deleted shard is only left out. Its file can be a newer one that did not go through the journal.
                if (record.Value == null) shards.Remove(record.Key);
                else shards[record.Key] = record.Value;
            }
            _Volume.WriteRecovered(shards);
            if (batches.Count > 0) _Sequence = batches.Keys.Last();
            // The shards are on the disk now, and not one is needed from here.
            foreach (int index in new int[] { 0, 1 }) File.Delete(FileOf(index));
            DirectorySync.Flush(_Directory);
            return isDamaged ? -1 : shards.Count;
        }

        /// <summary>
        /// Announce a small shard, before its file gets its name, so that a delete finds it from then on.
        /// </summary>
        /// <param name="id">Shard.</param>
        /// <returns>Ticket, or null when the journal is not in use.</returns>
        internal JournalTicket? Register(ShardId id)
        {
            lock (_Lock)
            {
                if (_IsStopped) return null;
                if (_Active == null)
                {
                    if (++_SmallWrites == _Options.StartAfter + 1) _Preparing = Task.Run(Prepare);
                    return null;
                }
                JournalTicket ticket = new JournalTicket(id);
                _Live[id] = ticket;
                return ticket;
            }
        }

        /// <summary>
        /// Give up a ticket that was not appended.
        /// </summary>
        /// <param name="ticket">Ticket.</param>
        internal void Cancel(JournalTicket ticket)
        {
            lock (_Lock) Forget(ticket);
        }

        /// <summary>
        /// Write a shard to the journal, and wait until it is on the disk.
        /// </summary>
        /// <param name="ticket">Ticket.</param>
        /// <param name="image">The whole file, whose name is in place already.</param>
        /// <returns>True when it is. False when the journal has no room: flush the file.</returns>
        /// <exception cref="IOException">The flush failed.</exception>
        internal Task<bool> AppendAsync(JournalTicket ticket, byte[] image)
        {
            lock (_Lock)
            {
                // Nothing is left to flush.
                if (ticket.IsDeleted) return Task.FromResult(true);
                if (_IsStopped || _PendingBytes + image.Length > _MaxPendingBytes)
                {
                    Forget(ticket);
                    return Task.FromResult(false);
                }
                ticket.Image = image;
                ticket.IsAppended = true;
                _PendingBytes += image.Length;
                _Pending.Add(ticket);
                Start();
            }
            return ticket.Done.Task;
        }

        /// <summary>
        /// Note that a shard was deleted, so that it does not return after a crash. As without a journal, nobody waits for that to be on the disk.
        /// </summary>
        /// <param name="id">Shard.</param>
        internal void Delete(ShardId id)
        {
            lock (_Lock)
            {
                if (!_Live.Remove(id, out JournalTicket? ticket)) return;
                ticket.IsDeleted = true;
                if (!ticket.IsAppended || _IsStopped) return;
                _Pending.Add(new JournalTicket(id) { IsDeleted = true, IsAppended = true });
                Start();
            }
        }

        /// <summary>
        /// Stop, and leave the files as they are: the disk is gone.
        /// </summary>
        internal void Abandon()
        {
            lock (_Lock) Stop();
        }

        /// <summary>
        /// Wait until an abandoned journal touches its files no more, and close them.
        /// </summary>
        /// <returns>False when that takes too long.</returns>
        internal bool Close()
        {
            if (!WaitForQuiet()) return false;
            lock (_Lock)
            {
                _Active?.Dispose();
                _Free?.Dispose();
                _Emptying?.Dispose();
                _Active = null;
                _Free = null;
                _Emptying = null;
                if (_FileSystem >= 0) DirectorySync.Close(_FileSystem);
                _FileSystem = -1;
            }
            return true;
        }

        /// <summary>
        /// Flush the files of all shards and empty the journal, so that the next start has nothing to do.
        /// </summary>
        public void Dispose()
        {
            bool isWhole;
            lock (_Lock)
            {
                // First of all, so that no shard comes into a segment while it is emptied. Who waits flushes the file of the shard.
                isWhole = !_IsStopped;
                Stop();
            }
            if (!WaitForQuiet()) return;
            if (isWhole && !_IsFailed)
            {
                try
                {
                    foreach (JournalSegment segment in new JournalSegment?[] { _Emptying, _Active }.OfType<JournalSegment>().Where(segment => segment.Offset > JournalFormat.Block))
                    {
                        SettleAsync(segment).GetAwaiter().GetResult();
                        Empty(segment);
                    }
                }
                catch (IOException)
                {
                    // It stays, and is read at the next start.
                }
            }
            Close();
        }

        private string FileOf(int index)
        {
            return Path.Combine(_Directory, index + ".pxj");
        }

        private bool WaitForQuiet()
        {
            while (true)
            {
                Task[] tasks;
                lock (_Lock) tasks = new Task[] { _Preparing, _Writing, _Checkpoint };
                if (!Task.WaitAll(tasks, _QuietTimeout)) return false;
                lock (_Lock)
                {
                    if (tasks[0] == _Preparing && tasks[1] == _Writing && tasks[2] == _Checkpoint) return true;
                }
            }
        }

        private void Prepare()
        {
            JournalSegment? first = null;
            JournalSegment? second = null;
            try
            {
                // Not where its files would be a notable part of the space.
                if (_Volume.FreeBytes < _Options.SegmentBytes * 40L && !_Options.IsForced) return;
                if (IsSupported(_Volume.Path)) _FileSystem = DirectorySync.Open(_Volume.Path);
                Directory.CreateDirectory(_Directory);
                DirectorySync.Flush(_Volume.Path);
                first = Create(0);
                second = Create(1);
                DirectorySync.Flush(_Directory);
                lock (_Lock)
                {
                    if (_IsStopped) return;
                    _Free = second;
                    _Active = first;
                    first = null;
                    second = null;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Shards are flushed one by one, as before, and the next start removes what is there.
            }
            finally
            {
                first?.Dispose();
                second?.Dispose();
            }
        }

        private JournalSegment Create(int index)
        {
            JournalSegment segment = new JournalSegment(File.OpenHandle(FileOf(index), FileMode.Create, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete));
            try
            {
                // Written and not only reserved, so that a flush later has no metadata to write.
                byte[] zeros = new byte[1048576];
                for (long offset = 0; offset < _Options.SegmentBytes; offset += zeros.Length)
                    RandomAccess.Write(segment.File, zeros.AsSpan(0, (int)Math.Min(zeros.Length, _Options.SegmentBytes - offset)), offset);
                RandomAccess.FlushToDisk(segment.File);
                Empty(segment);
                return segment;
            }
            catch (Exception)
            {
                segment.Dispose();
                throw;
            }
        }

        private void Empty(JournalSegment segment)
        {
            long epoch;
            lock (_Lock) epoch = ++_Epoch;
            RandomAccess.Write(segment.File, JournalFormat.Header(epoch), 0);
            DirectorySync.FlushData(segment.File);
            segment.Epoch = epoch;
            segment.Offset = JournalFormat.Block;
        }

        // Under the lock.
        private void Start()
        {
            if (_IsWriting || _IsStopped) return;
            _IsWriting = true;
            _Writing = FlushThreads.RunAsync(Write);
        }

        private void Write()
        {
            while (true)
            {
                List<JournalTicket> batch;
                JournalSegment active;
                int content = 0;
                int size;
                long sequence;
                lock (_Lock)
                {
                    if (_Pending.Count == 0 || _IsStopped)
                    {
                        _IsWriting = false;
                        return;
                    }
                    int count = 0;
                    int most = Math.Min(_MaxBatchBytes, _Options.SegmentBytes / 4);
                    while (count < _Pending.Count && (count == 0 || content + JournalFormat.SizeOf(_Pending[count]) <= most)) content += JournalFormat.SizeOf(_Pending[count++]);
                    batch = _Pending.GetRange(0, count);
                    _Pending.RemoveRange(0, count);
                    foreach (JournalTicket ticket in batch) _PendingBytes -= ticket.Image?.Length ?? 0;
                    size = JournalFormat.BlocksFor(content);
                    if (_Active!.Offset + size > _Options.SegmentBytes)
                    {
                        if (_Free == null)
                        {
                            // Both are full, and one is being emptied. Deletes wait for it.
                            foreach (JournalTicket ticket in batch)
                            {
                                if (ticket.Image == null)
                                {
                                    _Kept.Add(ticket);
                                    continue;
                                }
                                Forget(ticket);
                                ticket.Image = null;
                                ticket.Done.TrySetResult(false);
                            }
                            continue;
                        }
                        _Emptying = _Active;
                        _Active = _Free;
                        _Free = null;
                        _Checkpoint = CheckpointAsync(_Emptying);
                    }
                    active = _Active;
                    sequence = ++_Sequence;
                }

                byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
                try
                {
                    JournalFormat.WriteBatch(batch, active.Epoch, sequence, buffer.AsSpan(0, size));
                    RandomAccess.Write(active.File, buffer.AsSpan(0, size), active.Offset);
                    _Options.BeforeFlush?.Invoke();
                    DirectorySync.FlushData(active.File);
                }
                catch (Exception e)
                {
                    lock (_Lock)
                    {
                        _IsWriting = false;
                        _IsFailed = true;
                        Stop();
                    }
                    _Volume.CountError("A flush of the journal failed: " + e.Message, true);
                    IOException error = new IOException("The journal could not be flushed: " + e.Message, e);
                    foreach (JournalTicket ticket in batch) ticket.Done.TrySetException(error);
                    return;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                lock (_Lock)
                {
                    active.Offset += size;
                    foreach (JournalTicket ticket in batch)
                    {
                        if (ticket.Image == null) continue;
                        ticket.Image = null;
                        active.Tickets.Add(ticket);
                    }
                }
                foreach (JournalTicket ticket in batch) ticket.Done.TrySetResult(true);
            }
        }

        private async Task CheckpointAsync(JournalSegment segment)
        {
            // Not under the lock of the caller.
            await Task.Yield();
            try
            {
                if (_Options.BeforeSettle != null) await _Options.BeforeSettle().ConfigureAwait(false);
                await SettleAsync(segment).ConfigureAwait(false);
                lock (_Lock)
                {
                    if (_IsStopped) return;
                }
                await FlushThreads.RunAsync(() => Empty(segment)).ConfigureAwait(false);
                lock (_Lock)
                {
                    foreach (JournalTicket ticket in segment.Tickets) Forget(ticket);
                    segment.Tickets.Clear();
                    _Emptying = null;
                    _Free = segment;
                    // In front, because a shard can have come back since.
                    _Pending.InsertRange(0, _Kept);
                    _Kept.Clear();
                    if (_Pending.Count > 0) Start();
                }
            }
            catch (Exception e)
            {
                lock (_Lock)
                {
                    _IsFailed = true;
                    Stop();
                }
                _Volume.CountError("A flush failed: " + e.Message, true);
            }
        }

        // Every shard of a segment has its file and its name before it comes into the journal, so whatever flushes now covers them.
        private Task SettleAsync(JournalSegment segment)
        {
            if (_FileSystem >= 0) return FlushThreads.RunAsync(() => DirectorySync.FlushFileSystem(_FileSystem));
            List<ShardId> ids;
            lock (_Lock) ids = segment.Tickets.Where(ticket => !ticket.IsDeleted).Select(ticket => ticket.Id).Distinct().ToList();
            return _Volume.FlushPresentAsync(ids);
        }

        // Under the lock.
        private void Forget(JournalTicket ticket)
        {
            if (_Live.TryGetValue(ticket.Id, out JournalTicket? live) && ReferenceEquals(live, ticket)) _Live.Remove(ticket.Id);
        }

        // Under the lock. What is in the files stays there for the next start, and who waits flushes the file of the shard.
        private void Stop()
        {
            _IsStopped = true;
            List<JournalTicket> pending = _Pending;
            _Pending = new List<JournalTicket>();
            _PendingBytes = 0;
            foreach (JournalTicket ticket in pending)
            {
                ticket.Image = null;
                ticket.Done.TrySetResult(false);
            }
        }
    }
}
