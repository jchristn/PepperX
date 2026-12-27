namespace PepperX.Core.Nfs
{
    using System;
    using System.Buffers.Binary;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// NFS filehandles of a PepperX controller (FP7.1). A handle names an object by the export it was reached through and
    /// its object ID, so it stays valid across renames, restarts, and controllers; a handle of an NFSv4 pseudo-root folder
    /// names the folder's path. Every handle carries an HMAC-SHA256 tag under the cluster's filehandle secret, so a client
    /// cannot forge a handle for an object of an export it was not given. A handle is at most 36 bytes (NFSv3 allows 64).
    /// </summary>
    internal sealed class NfsFileHandleCodec
    {
        #region Internal-Members

        /// <summary>
        /// Kind byte of an object handle.
        /// </summary>
        internal const byte ObjectKind = 1;

        /// <summary>
        /// Kind byte of a pseudo-root folder handle.
        /// </summary>
        internal const byte PseudoKind = 2;

        /// <summary>
        /// A folder that lists the snapshots of a live folder (FP25).
        /// </summary>
        internal const byte SnapshotListKind = 3;

        /// <summary>
        /// A file or folder of a snapshot (FP25).
        /// </summary>
        internal const byte SnapshotNodeKind = 4;

        #endregion

        #region Private-Members

        private const byte _Magic0 = 0x50;
        private const byte _Magic1 = 0x58;
        private const byte _Version = 1;
        private const int _HeaderBytes = 4;
        private const int _KeyBytes = 8;
        private const int _ObjectIdBytes = 8;
        private const int _TagBytes = 16;
        private const int _NodeIdBytes = 18;
        private readonly byte[] _Secret;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="secret">Filehandle secret.</param>
        internal NfsFileHandleCodec(byte[] secret)
        {
            if (secret == null || secret.Length == 0) throw new ArgumentNullException(nameof(secret));
            _Secret = (byte[])secret.Clone();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The 8-byte key of an export ID or pseudo path: the first bytes of its SHA-256.
        /// </summary>
        /// <param name="text">Export ID or pseudo path.</param>
        /// <returns>Key.</returns>
        internal static ulong KeyOf(string text)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? String.Empty));
            return BinaryPrimitives.ReadUInt64BigEndian(hash);
        }

        /// <summary>
        /// The handle of an object of an export.
        /// </summary>
        /// <param name="exportKey">Export key.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>Handle bytes.</returns>
        internal byte[] EncodeObject(ulong exportKey, long objectId)
        {
            byte[] handle = new byte[_HeaderBytes + _KeyBytes + _ObjectIdBytes + _TagBytes];
            WriteHeader(handle, ObjectKind);
            BinaryPrimitives.WriteUInt64BigEndian(handle.AsSpan(_HeaderBytes), exportKey);
            BinaryPrimitives.WriteInt64BigEndian(handle.AsSpan(_HeaderBytes + _KeyBytes), objectId);
            Sign(handle);
            return handle;
        }

        /// <summary>
        /// The handle of a pseudo-root folder.
        /// </summary>
        /// <param name="pathKey">Key of the folder's path.</param>
        /// <returns>Handle bytes.</returns>
        internal byte[] EncodePseudo(ulong pathKey)
        {
            byte[] handle = new byte[_HeaderBytes + _KeyBytes + _TagBytes];
            WriteHeader(handle, PseudoKind);
            BinaryPrimitives.WriteUInt64BigEndian(handle.AsSpan(_HeaderBytes), pathKey);
            Sign(handle);
            return handle;
        }

        /// <summary>
        /// Decode a handle.
        /// </summary>
        /// <param name="handle">Handle bytes.</param>
        /// <param name="kind">Kind byte.</param>
        /// <param name="key">Export key or pseudo path key.</param>
        /// <param name="objectId">Object ID of an object handle, else 0.</param>
        /// <returns>True when the handle is one of this cluster's, untampered.</returns>
        internal bool TryDecode(ReadOnlySpan<byte> handle, out byte kind, out ulong key, out long objectId)
        {
            kind = 0;
            key = 0;
            objectId = 0;
            if (handle.Length < _HeaderBytes + _KeyBytes + _TagBytes) return false;
            if (handle[0] != _Magic0 || handle[1] != _Magic1 || handle[2] != _Version) return false;
            kind = handle[3];
            int expected = kind == ObjectKind ? _HeaderBytes + _KeyBytes + _ObjectIdBytes + _TagBytes : kind == PseudoKind ? _HeaderBytes + _KeyBytes + _TagBytes : -1;
            if (handle.Length != expected) return false;
            int body = expected - _TagBytes;
            if (!IsSigned(handle, body)) return false;
            key = BinaryPrimitives.ReadUInt64BigEndian(handle.Slice(_HeaderBytes));
            if (kind == ObjectKind) objectId = BinaryPrimitives.ReadInt64BigEndian(handle.Slice(_HeaderBytes + _KeyBytes));
            return true;
        }

        /// <summary>
        /// Build the handle of something under a <c>.snapshot</c>: 36 bytes for the folder that lists the snapshots, 62 for the rest,
        /// which is within the 64 of NFSv3.
        /// </summary>
        /// <param name="handle">What it names.</param>
        /// <returns>Handle bytes.</returns>
        internal byte[] EncodeSnapshot(NfsSnapshotHandle handle)
        {
            ArgumentNullException.ThrowIfNull(handle);
            int body = _HeaderBytes + _KeyBytes + _ObjectIdBytes + (handle.IsList ? 0 : _KeyBytes + _NodeIdBytes);
            byte[] bytes = new byte[body + _TagBytes];
            WriteHeader(bytes, handle.IsList ? SnapshotListKind : SnapshotNodeKind);
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(_HeaderBytes), handle.ExportKey);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(_HeaderBytes + _KeyBytes), handle.FolderId);
            if (!handle.IsList)
            {
                int at = _HeaderBytes + _KeyBytes + _ObjectIdBytes;
                BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(at), handle.SnapshotKey);
                Convert.FromHexString(handle.NodeId).CopyTo(bytes.AsSpan(at + _KeyBytes));
            }
            Sign(bytes);
            return bytes;
        }

        /// <summary>
        /// Read a handle of <see cref="EncodeSnapshot"/>.
        /// </summary>
        /// <param name="handle">Handle bytes.</param>
        /// <returns>What it names, or null when it is not such a handle, or was not made with this secret.</returns>
        internal NfsSnapshotHandle? DecodeSnapshot(ReadOnlySpan<byte> handle)
        {
            if (handle.Length < _HeaderBytes || handle[0] != _Magic0 || handle[1] != _Magic1 || handle[2] != _Version) return null;
            bool list = handle[3] == SnapshotListKind;
            if (!list && handle[3] != SnapshotNodeKind) return null;
            int body = _HeaderBytes + _KeyBytes + _ObjectIdBytes + (list ? 0 : _KeyBytes + _NodeIdBytes);
            if (handle.Length != body + _TagBytes || !IsSigned(handle, body)) return null;
            ulong export = BinaryPrimitives.ReadUInt64BigEndian(handle.Slice(_HeaderBytes));
            long folder = BinaryPrimitives.ReadInt64BigEndian(handle.Slice(_HeaderBytes + _KeyBytes));
            if (list) return new NfsSnapshotHandle(export, folder, 0, String.Empty);
            int at = _HeaderBytes + _KeyBytes + _ObjectIdBytes;
            return new NfsSnapshotHandle(export, folder, BinaryPrimitives.ReadUInt64BigEndian(handle.Slice(at)), Convert.ToHexString(handle.Slice(at + _KeyBytes, _NodeIdBytes)).ToLowerInvariant());
        }

        #endregion

        #region Private-Methods

        private static void WriteHeader(byte[] handle, byte kind)
        {
            handle[0] = _Magic0;
            handle[1] = _Magic1;
            handle[2] = _Version;
            handle[3] = kind;
        }

        private bool IsSigned(ReadOnlySpan<byte> handle, int body)
        {
            Span<byte> tag = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(_Secret, handle.Slice(0, body), tag);
            return CryptographicOperations.FixedTimeEquals(tag.Slice(0, _TagBytes), handle.Slice(body, _TagBytes));
        }

        private void Sign(byte[] handle)
        {
            int body = handle.Length - _TagBytes;
            Span<byte> tag = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(_Secret, handle.AsSpan(0, body), tag);
            tag.Slice(0, _TagBytes).CopyTo(handle.AsSpan(body));
        }

        #endregion
    }
}
