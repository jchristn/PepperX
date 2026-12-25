namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Buffers.Binary;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// NFS file handles Warden issues (FP9.5): the frontend container's ID and the node's object ID, signed with a key derived
    /// from <c>Auth.SecretEncryptionKey</c>, so handles survive restarts and every replica accepts the others'. A handle names
    /// no tenant: the container is read in the caller's tenant, so a handle taken to another tenant names nothing there.
    /// Fits the 64-byte NFSv3 limit. Thread-safe.
    /// </summary>
    public sealed class WardenNfsHandleCodec
    {
        /// <summary>
        /// Kind byte of a handle that names an object in a container.
        /// </summary>
        public const byte ObjectKind = 1;

        /// <summary>
        /// Kind byte of the handle of the pseudo root, which joins the caller's containers.
        /// </summary>
        public const byte PseudoKind = 2;

        /// <summary>
        /// The longest container ID a handle carries.
        /// </summary>
        public const int MaxContainerIdBytes = 32;

        private const byte _Magic0 = 0x57;
        private const byte _Magic1 = 0x4E;
        private const byte _Version = 1;
        private const int _HeaderBytes = 4;
        private const int _LengthBytes = 1;
        private const int _ObjectIdBytes = 8;
        private const int _TagBytes = 16;
        private const int _KeyBytes = 32;
        private const string _KeyInfo = "pepperx-warden-nfs-file-handles-v1";
        private readonly byte[] _Key;

        /// <summary>
        /// Instantiate with a key derived from a master secret.
        /// </summary>
        /// <param name="masterSecret">Warden's secret encryption key.</param>
        /// <exception cref="ArgumentException">The secret is null or empty.</exception>
        public WardenNfsHandleCodec(byte[] masterSecret)
        {
            if (masterSecret == null || masterSecret.Length == 0) throw new ArgumentException("A master secret is required.", nameof(masterSecret));
            _Key = HKDF.DeriveKey(HashAlgorithmName.SHA256, masterSecret, _KeyBytes, null, Encoding.ASCII.GetBytes(_KeyInfo));
        }

        /// <summary>
        /// The handle of an object.
        /// </summary>
        /// <param name="containerId">Frontend container ID (ASCII, at most <see cref="MaxContainerIdBytes"/> bytes).</param>
        /// <param name="objectId">Object ID; 0 for the container's root folder.</param>
        /// <returns>Handle bytes.</returns>
        /// <exception cref="ArgumentException">The container ID is empty, not ASCII, or too long.</exception>
        public byte[] EncodeObject(string containerId, long objectId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentException("A container ID is required.", nameof(containerId));
            byte[] id = Encoding.ASCII.GetBytes(containerId);
            if (id.Length > MaxContainerIdBytes || !String.Equals(Encoding.ASCII.GetString(id), containerId, StringComparison.Ordinal))
                throw new ArgumentException("A container ID in a file handle is ASCII of at most " + MaxContainerIdBytes + " bytes.", nameof(containerId));
            byte[] handle = new byte[_HeaderBytes + _LengthBytes + id.Length + _ObjectIdBytes + _TagBytes];
            WriteHeader(handle, ObjectKind);
            handle[_HeaderBytes] = (byte)id.Length;
            id.CopyTo(handle.AsSpan(_HeaderBytes + _LengthBytes));
            BinaryPrimitives.WriteInt64BigEndian(handle.AsSpan(_HeaderBytes + _LengthBytes + id.Length), objectId);
            Sign(handle);
            return handle;
        }

        /// <summary>
        /// The handle of the pseudo root.
        /// </summary>
        /// <returns>Handle bytes.</returns>
        public byte[] EncodePseudo()
        {
            byte[] handle = new byte[_HeaderBytes + _TagBytes];
            WriteHeader(handle, PseudoKind);
            Sign(handle);
            return handle;
        }

        /// <summary>
        /// Decode and verify a handle.
        /// </summary>
        /// <param name="handle">Handle bytes.</param>
        /// <param name="kind">Kind byte.</param>
        /// <param name="containerId">Container ID of an object handle, else empty.</param>
        /// <param name="objectId">Object ID of an object handle, else 0.</param>
        /// <returns>True when the handle is well formed and its signature verifies.</returns>
        public bool TryDecode(ReadOnlySpan<byte> handle, out byte kind, out string containerId, out long objectId)
        {
            kind = 0;
            containerId = String.Empty;
            objectId = 0;
            if (handle.Length < _HeaderBytes + _TagBytes) return false;
            if (handle[0] != _Magic0 || handle[1] != _Magic1 || handle[2] != _Version) return false;
            byte found = handle[3];
            int idLength = 0;
            int expected;
            if (found == PseudoKind)
            {
                expected = _HeaderBytes + _TagBytes;
            }
            else if (found == ObjectKind)
            {
                if (handle.Length < _HeaderBytes + _LengthBytes) return false;
                idLength = handle[_HeaderBytes];
                if (idLength == 0 || idLength > MaxContainerIdBytes) return false;
                expected = _HeaderBytes + _LengthBytes + idLength + _ObjectIdBytes + _TagBytes;
            }
            else
            {
                return false;
            }

            if (handle.Length != expected) return false;
            int body = expected - _TagBytes;
            Span<byte> tag = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(_Key, handle.Slice(0, body), tag);
            if (!CryptographicOperations.FixedTimeEquals(tag.Slice(0, _TagBytes), handle.Slice(body, _TagBytes))) return false;
            kind = found;
            if (found == ObjectKind)
            {
                containerId = Encoding.ASCII.GetString(handle.Slice(_HeaderBytes + _LengthBytes, idLength));
                objectId = BinaryPrimitives.ReadInt64BigEndian(handle.Slice(_HeaderBytes + _LengthBytes + idLength));
                if (objectId < 0) return false;
            }

            return true;
        }

        private static void WriteHeader(byte[] handle, byte kind)
        {
            handle[0] = _Magic0;
            handle[1] = _Magic1;
            handle[2] = _Version;
            handle[3] = kind;
        }

        private void Sign(byte[] handle)
        {
            int body = handle.Length - _TagBytes;
            Span<byte> tag = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(_Key, handle.AsSpan(0, body), tag);
            tag.Slice(0, _TagBytes).CopyTo(handle.AsSpan(body));
        }
    }
}
