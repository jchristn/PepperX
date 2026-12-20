namespace PepperX.StorageNode.Core.Format
{
    using System;
    using Microsoft.Win32.SafeHandles;

    /// <summary>
    /// Chunks of a shard file. It owns the file handle, so a shard that is deleted while it is read stays readable until the reader closes.
    /// </summary>
    internal sealed class FileChunkSource : ChunkSource
    {
        internal override bool NeedsBuffer => true;

        private readonly SafeFileHandle _File;
        private readonly long _BodyOffset;
        private readonly int _ChunkBytes;
        private readonly string _Name;

        internal FileChunkSource(SafeFileHandle file, long bodyOffset, int chunkBytes, string name)
        {
            _File = file;
            _BodyOffset = bodyOffset;
            _ChunkBytes = chunkBytes;
            _Name = name;
        }

        internal override ReadOnlyMemory<byte> Read(int index, int length, byte[] buffer)
        {
            ShardFile.ReadExactly(_File, buffer.AsSpan(0, length), _BodyOffset + (long)index * _ChunkBytes, _Name);
            return buffer.AsMemory(0, length);
        }

        public override void Dispose()
        {
            _File.Dispose();
        }
    }
}
