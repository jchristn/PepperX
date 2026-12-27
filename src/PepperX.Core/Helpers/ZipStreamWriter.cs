namespace PepperX.Core.Helpers
{
    using System;
    using System.Buffers;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.IO.Hashing;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Writes a zip archive to a stream that cannot seek, entry by entry (archive/FILE_PROTOCOLS_PLAN.md FP28). Nothing is kept but the
    /// archive's directory: about 60 bytes and the name for each entry. Zip64 where a file, the archive, or the number of entries
    /// needs it. <c>System.IO.Compression.ZipArchive</c> does this too, but does not say in the header of a file over 4 GB that it is
    /// one, and macOS then cannot read what follows it. Not thread-safe.
    /// </summary>
    internal sealed class ZipStreamWriter
    {
        #region Private-Members

        private const uint _LocalSignature = 0x04034b50;
        private const uint _DescriptorSignature = 0x08074b50;
        private const uint _CentralSignature = 0x02014b50;
        private const uint _End64Signature = 0x06064b50;
        private const uint _Locator64Signature = 0x07064b50;
        private const uint _EndSignature = 0x06054b50;
        private const ushort _Version = 20;
        private const ushort _Version64 = 45;
        // Made by: Unix, so the attributes hold a mode.
        private const ushort _MadeByUnix = 3 << 8;
        private const ushort _FlagDescriptor = 0x0008;
        private const ushort _FlagUtf8 = 0x0800;
        private const ushort _Deflate = 8;
        private const ushort _Extra64 = 0x0001;
        private const ushort _ExtraTime = 0x5455;
        private const int _TimeBytes = 9;
        private const int _CopyBytes = 128 * 1024;
        private const int _DirectoryChunk = 64 * 1024;
        private const int _DosDirectory = 0x10;
        // From this size on a file is written as Zip64: deflate can make a file a little larger, so a little under 4 GB.
        private const long _Large = 0xFF000000L;
        private const uint _In64 = UInt32.MaxValue;
        private static readonly DateTime _Earliest = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime _Latest = new DateTime(2107, 12, 31, 23, 59, 58, DateTimeKind.Utc);
        private readonly Stream _Out;
        private readonly List<MemoryStream> _Directory = new List<MemoryStream>();
        private long _Position = 0;
        private long _Entries = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="output">Where the archive goes; written forward only, and left open.</param>
        internal ZipStreamWriter(Stream output)
        {
            _Out = output ?? throw new ArgumentNullException(nameof(output));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write an entry whose content is small and at hand: a folder, a link, an empty file, a note.
        /// </summary>
        /// <param name="name">Name, with '/' between its parts; a folder's ends in one.</param>
        /// <param name="unixMode">Unix mode with the file type bits.</param>
        /// <param name="modifiedUtc">Modification time.</param>
        /// <param name="content">Content.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task WriteAsync(string name, int unixMode, DateTime modifiedUtc, ReadOnlyMemory<byte> content, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(name);
            uint crc = Crc32.HashToUInt32(content.Span);
            long at = _Position;
            await SendAsync(Local(bytes, modifiedUtc, 0, false, crc, (uint)content.Length), token).ConfigureAwait(false);
            await SendAsync(content, token).ConfigureAwait(false);
            Remember(bytes, unixMode, modifiedUtc, 0, crc, content.Length, content.Length, at, false);
        }

        /// <summary>
        /// Write a file, compressed while it is read.
        /// </summary>
        /// <param name="name">Name, with '/' between its parts.</param>
        /// <param name="unixMode">Unix mode with the file type bits.</param>
        /// <param name="modifiedUtc">Modification time.</param>
        /// <param name="content">Content.</param>
        /// <param name="length">Its length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="IOException">The content is not as long as it was said to be.</exception>
        internal async Task WriteAsync(string name, int unixMode, DateTime modifiedUtc, Stream content, long length, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(name);
            bool large = length >= _Large;
            long at = _Position;
            await SendAsync(Local(bytes, modifiedUtc, _Deflate, large, 0, 0), token).ConfigureAwait(false);
            long start = _Position;
            Crc32 crc = new Crc32();
            long read = 0;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_CopyBytes);
            try
            {
                await using (DeflateStream deflate = new DeflateStream(new CountedStream(this), CompressionLevel.Fastest))
                {
                    int got;
                    while ((got = await content.ReadAsync(buffer.AsMemory(0, _CopyBytes), token).ConfigureAwait(false)) > 0)
                    {
                        crc.Append(buffer.AsSpan(0, got));
                        read += got;
                        await deflate.WriteAsync(buffer.AsMemory(0, got), token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            if (read != length) throw new IOException("A file of " + length + " bytes gave " + read + " bytes.");

            long compressed = _Position - start;
            uint sum = crc.GetCurrentHashAsUInt32();
            byte[] descriptor = new byte[large ? 24 : 16];
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor, _DescriptorSignature);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(4), sum);
            if (large)
            {
                BinaryPrimitives.WriteInt64LittleEndian(descriptor.AsSpan(8), compressed);
                BinaryPrimitives.WriteInt64LittleEndian(descriptor.AsSpan(16), read);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(8), (uint)compressed);
                BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(12), (uint)read);
            }
            await SendAsync(descriptor, token).ConfigureAwait(false);
            Remember(bytes, unixMode, modifiedUtc, _Deflate, sum, compressed, read, at, large);
        }

        /// <summary>
        /// Write the archive's directory. An archive without it is not one, so a reader can tell when the writing was cut short.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task FinishAsync(CancellationToken token)
        {
            long at = _Position;
            foreach (MemoryStream chunk in _Directory) await SendAsync(chunk.GetBuffer().AsMemory(0, (int)chunk.Length), token).ConfigureAwait(false);
            long size = _Position - at;
            bool large = _Entries >= UInt16.MaxValue || at >= _In64 || size >= _In64;
            byte[] end = new byte[(large ? 76 : 0) + 22];
            Span<byte> tail = end;
            if (large)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(tail, _End64Signature);
                BinaryPrimitives.WriteInt64LittleEndian(tail.Slice(4), 44);
                BinaryPrimitives.WriteUInt16LittleEndian(tail.Slice(12), _MadeByUnix | _Version64);
                BinaryPrimitives.WriteUInt16LittleEndian(tail.Slice(14), _Version64);
                BinaryPrimitives.WriteInt64LittleEndian(tail.Slice(24), _Entries);
                BinaryPrimitives.WriteInt64LittleEndian(tail.Slice(32), _Entries);
                BinaryPrimitives.WriteInt64LittleEndian(tail.Slice(40), size);
                BinaryPrimitives.WriteInt64LittleEndian(tail.Slice(48), at);
                BinaryPrimitives.WriteUInt32LittleEndian(tail.Slice(56), _Locator64Signature);
                BinaryPrimitives.WriteInt64LittleEndian(tail.Slice(64), at + size);
                BinaryPrimitives.WriteUInt32LittleEndian(tail.Slice(72), 1);
                tail = tail.Slice(76);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(tail, _EndSignature);
            ushort count = (ushort)Math.Min(_Entries, UInt16.MaxValue);
            BinaryPrimitives.WriteUInt16LittleEndian(tail.Slice(8), count);
            BinaryPrimitives.WriteUInt16LittleEndian(tail.Slice(10), count);
            BinaryPrimitives.WriteUInt32LittleEndian(tail.Slice(12), (uint)Math.Min(size, _In64));
            BinaryPrimitives.WriteUInt32LittleEndian(tail.Slice(16), (uint)Math.Min(at, _In64));
            await SendAsync(end, token).ConfigureAwait(false);
            await _Out.FlushAsync(token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async ValueTask SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            if (bytes.Length == 0) return;
            await _Out.WriteAsync(bytes, token).ConfigureAwait(false);
            _Position += bytes.Length;
        }

        private static byte[] Local(byte[] name, DateTime modified, ushort method, bool large, uint crc, uint size)
        {
            bool streamed = method != 0;
            int extra = _TimeBytes + (large ? 20 : 0);
            byte[] header = new byte[30 + name.Length + extra];
            BinaryPrimitives.WriteUInt32LittleEndian(header, _LocalSignature);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), large ? _Version64 : _Version);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)(_FlagUtf8 | (streamed ? _FlagDescriptor : 0)));
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), method);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(10), DosTime(modified));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), crc);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18), large ? _In64 : size);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(22), large ? _In64 : size);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), (ushort)name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), (ushort)extra);
            name.CopyTo(header.AsSpan(30));
            Span<byte> rest = header.AsSpan(30 + name.Length);
            if (large)
            {
                // The sizes follow the data; their place here says that they take 8 bytes there.
                BinaryPrimitives.WriteUInt16LittleEndian(rest, _Extra64);
                BinaryPrimitives.WriteUInt16LittleEndian(rest.Slice(2), 16);
                rest = rest.Slice(20);
            }
            Time(rest, modified);
            return header;
        }

        private void Remember(byte[] name, int unixMode, DateTime modified, ushort method, uint crc, long compressed, long size, long at, bool large)
        {
            large = large || at >= _In64;
            int extra = _TimeBytes + (large ? 28 : 0);
            byte[] record = new byte[46 + name.Length + extra];
            BinaryPrimitives.WriteUInt32LittleEndian(record, _CentralSignature);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)(_MadeByUnix | (large ? _Version64 : _Version)));
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), large ? _Version64 : _Version);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), (ushort)(_FlagUtf8 | (method != 0 ? _FlagDescriptor : 0)));
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(10), method);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), DosTime(modified));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), crc);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(20), large ? _In64 : (uint)compressed);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(24), large ? _In64 : (uint)size);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(28), (ushort)name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(30), (ushort)extra);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(38), ((uint)unixMode << 16) | (name.Length > 0 && name[name.Length - 1] == (byte)'/' ? (uint)_DosDirectory : 0));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(42), large ? _In64 : (uint)at);
            name.CopyTo(record.AsSpan(46));
            Span<byte> rest = record.AsSpan(46 + name.Length);
            if (large)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(rest, _Extra64);
                BinaryPrimitives.WriteUInt16LittleEndian(rest.Slice(2), 24);
                BinaryPrimitives.WriteInt64LittleEndian(rest.Slice(4), size);
                BinaryPrimitives.WriteInt64LittleEndian(rest.Slice(12), compressed);
                BinaryPrimitives.WriteInt64LittleEndian(rest.Slice(20), at);
                rest = rest.Slice(28);
            }
            Time(rest, modified);

            if (_Directory.Count == 0 || _Directory[_Directory.Count - 1].Length + record.Length > _DirectoryChunk) _Directory.Add(new MemoryStream(Math.Max(record.Length, _Directory.Count == 0 ? 256 : _DirectoryChunk)));
            _Directory[_Directory.Count - 1].Write(record);
            _Entries++;
        }

        // The modification time in UTC seconds: the time in the header has no time zone.
        private static void Time(Span<byte> extra, DateTime modified)
        {
            long seconds = Math.Clamp(new DateTimeOffset(modified.ToUniversalTime()).ToUnixTimeSeconds(), Int32.MinValue, Int32.MaxValue);
            BinaryPrimitives.WriteUInt16LittleEndian(extra, _ExtraTime);
            BinaryPrimitives.WriteUInt16LittleEndian(extra.Slice(2), 5);
            extra[4] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(extra.Slice(5), (int)seconds);
        }

        private static uint DosTime(DateTime modified)
        {
            DateTime at = modified.ToUniversalTime();
            if (at < _Earliest) at = _Earliest;
            if (at > _Latest) at = _Latest;
            int time = (at.Hour << 11) | (at.Minute << 5) | (at.Second / 2);
            int date = ((at.Year - 1980) << 9) | (at.Month << 5) | at.Day;
            return ((uint)date << 16) | (uint)time;
        }

        #endregion

        #region Private-Classes

        // Where the compressor writes: the archive, counted.
        private sealed class CountedStream : Stream
        {
            private readonly ZipStreamWriter _Zip;

            public override bool CanRead => false;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            internal CountedStream(ZipStreamWriter zip)
            {
                _Zip = zip;
            }

            public override void Flush()
            {
            }

            public override Task FlushAsync(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException("The archive is written asynchronously.");
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return _Zip.SendAsync(buffer, cancellationToken);
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return _Zip.SendAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            }
        }

        #endregion
    }
}
