namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Buffers;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Win32.SafeHandles;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Telemetry;

    /// <summary>
    /// Writes a shard to a temp file, moves it into place, and flushes the file and its directory. A shard of one small chunk takes one
    /// write.
    /// </summary>
    internal sealed class DiskShardWriter : IShardWriter
    {
        private const int _SmallChunkBytes = 65536;
        private readonly DiskShardVolume _Volume;
        private readonly ShardHead _Head;
        private readonly ShardImage _Image;
        private readonly string _Temp;
        private readonly string _Final;
        private readonly bool _DeferFlush;
        private readonly Action<ShardInventoryEntry> _Published;
        private readonly Action<bool> _Ended;
        private SafeFileHandle? _File = null;
        private byte[]? _Held = null;
        private int _HeldLength = 0;
        private long _Offset = 0;
        private byte[]? _Whole = null;
        private JournalTicket? _Ticket = null;
        // The one that gave the ticket. The volume has another one when its disk was away meanwhile.
        private ShardJournal? _Journal = null;
        private Task? _Flush = null;
        private bool _IsComplete = false;
        private bool _IsDisposed = false;

        internal DiskShardWriter(DiskShardVolume volume, ShardHead head, string temp, string final, bool deferFlush, Action<ShardInventoryEntry> published, Action<bool> ended)
        {
            _Volume = volume;
            _Head = head;
            _Image = new ShardImage(head);
            _Temp = temp;
            _Final = final;
            _DeferFlush = deferFlush;
            _Published = published;
            _Ended = ended;
        }

        public Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, uint crc32c, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (chunk.Length == 0) return Task.CompletedTask;
            Check(() => _Image.AddChunk(chunk.Span, crc32c));
            if (_File == null && _Held == null && chunk.Length <= _SmallChunkBytes)
            {
                // Perhaps the only chunk: it is written together with what surrounds it.
                _Held = ArrayPool<byte>.Shared.Rent(chunk.Length);
                _HeldLength = chunk.Length;
                chunk.CopyTo(_Held);
                return Task.CompletedTask;
            }
            Store(() =>
            {
                WriteHeld();
                Append(chunk);
            });
            return Task.CompletedTask;
        }

        public async Task<ShardWriteResult> CompleteAsync(ReadOnlyMemory<byte> trailerJson, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            byte[] end = _Image.Finish(trailerJson.Span, out byte[] sha);
            Store(() =>
            {
                if (_File == null)
                {
                    Open();
                    _Whole = new byte[_Image.Start.Length + _HeldLength + end.Length];
                    _Image.Start.CopyTo(_Whole);
                    if (_Held != null) _Held.AsMemory(0, _HeldLength).CopyTo(_Whole.AsMemory(_Image.Start.Length));
                    end.CopyTo(_Whole.AsMemory(_Image.Start.Length + _HeldLength));
                    RandomAccess.Write(_File!, _Whole, 0);
                    _Offset = _Whole.Length;
                }
                else
                {
                    WriteHeld();
                    Append(end);
                }
                _Volume.EnsureDirectory(Path.GetDirectoryName(_Final)!);
                if (_Whole != null && !_DeferFlush && _Whole.Length <= ShardJournal.MaxImageBytes)
                {
                    _Journal = _Volume.Journal;
                    _Ticket = _Journal?.Register(_Head.ToId());
                }
                // Moved first, then flushed: on a journaling file system the flush of the file carries its new name too. Nobody is told of
                // the shard before both flushes are done, and a file that a crash left torn fails its checksums.
                File.Move(_Temp, _Final, false);
            });
            _IsComplete = true;
            _Published(new ShardInventoryEntry { ExtentId = _Head.ExtentId, ShardIndex = _Head.ShardIndex, Generation = _Head.Generation, VolumeId = _Volume.VolumeId, FileSizeBytes = _Offset, LastWriteUtc = DateTime.UtcNow });
            if (!_DeferFlush)
            {
                _Flush = FlushAsync(_File!);
                await _Flush.ConfigureAwait(false);
            }
            return new ShardWriteResult { ExtentId = _Head.ExtentId, ShardIndex = _Head.ShardIndex, Generation = _Head.Generation, VolumeId = _Volume.VolumeId, BodySizeBytes = _Image.BodyLength, BodySha256 = Convert.ToHexStringLower(sha), ChunkCount = _Image.Crcs.Count, Flushed = !_DeferFlush };
        }

        public ValueTask DisposeAsync()
        {
            if (_IsDisposed) return ValueTask.CompletedTask;
            _IsDisposed = true;
            // Who gave up on the write closes it while the flush runs. The file stays open until then, because a flush through it may answer for
            // other writers too, and nobody waits for that, because the disk may hang.
            if (_Flush != null && !_Flush.IsCompleted) _ = CloseAfterFlushAsync(_Flush);
            else Close();
            return ValueTask.CompletedTask;
        }

        private async Task CloseAfterFlushAsync(Task flush)
        {
            await flush.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Close();
        }

        private void Close()
        {
            _File?.Dispose();
            if (_Ticket != null) _Journal!.Cancel(_Ticket);
            if (_Held != null) ArrayPool<byte>.Shared.Return(_Held);
            _Held = null;
            _Image.Dispose();
            if (!_IsComplete) TryDelete(_Temp);
            _Ended(_IsComplete);
        }

        private async Task FlushAsync(SafeFileHandle file)
        {
            try
            {
                long started = Stopwatch.GetTimestamp();
                JournalTicket? ticket = _Ticket;
                _Ticket = null;
                if (ticket == null || !await _Journal!.AppendAsync(ticket, _Whole!).ConfigureAwait(false))
                    await _Volume.Flushes.FlushAsync(file, Path.GetDirectoryName(_Final)!).ConfigureAwait(false);
                StorageNodeTelemetry.FlushDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds);
            }
            catch (IOException e)
            {
                // The pages may be gone, and a second flush would not say so.
                _IsComplete = false;
                TryDelete(_Final);
                _Volume.CountError("A flush failed: " + e.Message, true);
                throw new StorageNodeException(StorageNodeErrorEnum.VolumeReadOnly, "Shard " + _Head.ToId() + " could not be flushed to volume " + _Volume.VolumeId + ": " + e.Message, e);
            }
        }

        private void Check(Action action)
        {
            try
            {
                action();
            }
            catch (InvalidDataException e)
            {
                throw new StorageNodeException(StorageNodeErrorEnum.ChecksumMismatch, "Shard " + _Head.ToId() + ": " + e.Message, e);
            }
        }

        private void Store(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                if (IsNoSpace(e)) throw new StorageNodeException(StorageNodeErrorEnum.InsufficientStorage, "Volume " + _Volume.VolumeId + " is full.", e);
                if (File.Exists(_Final)) throw new StorageNodeException(StorageNodeErrorEnum.Conflict, "Shard " + _Head.ToId() + " exists already.", e);
                _Volume.CountError("A write failed: " + e.Message, true);
                throw new StorageNodeException(StorageNodeErrorEnum.VolumeReadOnly, "Shard " + _Head.ToId() + " could not be written to volume " + _Volume.VolumeId + ": " + e.Message, e);
            }
        }

        private void Open()
        {
            _File = File.OpenHandle(_Temp, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        }

        private void WriteHeld()
        {
            if (_File == null)
            {
                Open();
                Append(_Image.Start);
            }
            if (_Held == null) return;
            Append(_Held.AsMemory(0, _HeldLength));
            ArrayPool<byte>.Shared.Return(_Held);
            _Held = null;
        }

        private void Append(ReadOnlyMemory<byte> bytes)
        {
            RandomAccess.Write(_File!, bytes.Span, _Offset);
            _Offset += bytes.Length;
        }

        private static bool IsNoSpace(Exception e)
        {
            int code = e.HResult & 0xFFFF;
            return OperatingSystem.IsWindows() ? code == 112 || code == 39 : code == 28;
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // A temp file goes when the storage node starts again.
            }
        }
    }
}
