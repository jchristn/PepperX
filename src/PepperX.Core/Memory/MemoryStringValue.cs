namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using PepperX.Core.Enums;

    /// <summary>
    /// A string value: an immutable segmented payload. When the value came through the Memory storage driver it
    /// also references the payload record, whose bytes move from staged to entry bytes while the entry owns it.
    /// A value built from metadata alone (no stored payload) carries only its length.
    /// </summary>
    public sealed class MemoryStringValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.String;

        /// <summary>
        /// Accounted bytes: the payload length plus 24 per 64 KiB segment.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return _ValueBytes;
            }
        }

        /// <summary>
        /// Always zero.
        /// </summary>
        public override long MemberCount => 0;

        /// <summary>
        /// The payload, or null for a value built from metadata alone.
        /// </summary>
        public MemoryPayload? Payload
        {
            get
            {
                if (_Payload != null) return _Payload;
                return _Content != null ? _Content() : null;
            }
        }

        /// <summary>
        /// True for a value whose bytes are the object's stored content (inline or a piece list written through the file
        /// data path), read on each use: its checksums and ETag are the object's, not computed from the value.
        /// </summary>
        public bool ContentBacked
        {
            get
            {
                return _Content != null;
            }
        }

        /// <summary>
        /// The payload record the value owns, or null.
        /// </summary>
        public MemoryPayloadRecord? Record
        {
            get
            {
                return _Record;
            }
        }

        /// <summary>
        /// Payloads this value holds together with others (hard links, versions of a file with pieces in common), charged once among
        /// them and not in <see cref="ValueBytes"/>; null when the value is charged for what it holds.
        /// </summary>
        internal IReadOnlyList<MemoryPayload>? SharedPayloads
        {
            get
            {
                return _SharedPayloads;
            }
        }

        /// <summary>
        /// The payload this value is charged for itself, or null: a stored record's is charged with the record.
        /// </summary>
        internal MemoryPayload? NativePayload
        {
            get
            {
                return _Record == null && _SharedPayloads == null ? _Payload : null;
            }
        }

        /// <summary>
        /// Length in bytes.
        /// </summary>
        public long Length
        {
            get
            {
                return _Length;
            }
        }

        /// <summary>
        /// Lowercase hex SHA-256 of the payload: the record's when the value came through the storage driver,
        /// otherwise computed on first use and cached (engine-written strings defer hashing until a protocol that
        /// reports it reads the value). Empty when the value has no payload.
        /// </summary>
        public string Sha256
        {
            get
            {
                if (_Record != null) return _Record.Sha256;
                if (_Payload == null) return String.Empty;
                if (_Sha256 == null) ComputeHashes();
                return _Sha256!;
            }
        }

        /// <summary>
        /// Lowercase hex MD5 of the payload, like <see cref="Sha256"/>.
        /// </summary>
        public string Md5
        {
            get
            {
                if (_Record != null) return _Record.Md5;
                if (_Payload == null) return String.Empty;
                if (_Md5 == null) ComputeHashes();
                return _Md5!;
            }
        }

        #endregion

        #region Private-Members

        private string? _Sha256 = null;
        private string? _Md5 = null;

        private readonly MemoryPayload? _Payload;
        private readonly Func<MemoryPayload>? _Content;
        private readonly MemoryPayloadRecord? _Record;
        private readonly long _Length;
        private readonly long _ValueBytes;
        private readonly IReadOnlyList<MemoryPayload>? _SharedPayloads = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A value over a payload the engine built (no payload record).
        /// </summary>
        /// <param name="payload">Payload.</param>
        public MemoryStringValue(MemoryPayload payload)
        {
            _Payload = payload ?? throw new ArgumentNullException(nameof(payload));
            _Length = payload.Length;
            _ValueBytes = MemoryAccountant.StringValueBytes(payload.Length);
        }

        /// <summary>
        /// A value over a payload record written by the Memory storage driver.
        /// </summary>
        /// <param name="record">Record.</param>
        public MemoryStringValue(MemoryPayloadRecord record)
        {
            _Record = record ?? throw new ArgumentNullException(nameof(record));
            _Payload = record.Payload;
            _Length = record.Payload.Length;
            _ValueBytes = record.AccountedBytes;
        }

        /// <summary>
        /// A value known only by its length (metadata written without a Memory payload).
        /// </summary>
        /// <param name="length">Length in bytes.</param>
        public MemoryStringValue(long length)
        {
            _Length = length < 0 ? 0 : length;
            _ValueBytes = MemoryAccountant.StringValueBytes(_Length);
        }

        /// <summary>
        /// Instantiate a string whose content is in payloads it may hold together with others: inline content, or a piece list.
        /// </summary>
        /// <param name="length">Length in bytes, holes included.</param>
        /// <param name="pieces">Pieces that describe the content.</param>
        /// <param name="shared">The payloads, each once, or null for none.</param>
        /// <param name="content">Builds the whole content for the commands that read one payload.</param>
        internal MemoryStringValue(long length, int pieces, IReadOnlyList<MemoryPayload>? shared, Func<MemoryPayload> content)
        {
            _Length = length < 0 ? 0 : length;
            _ValueBytes = MemoryAccountant.PieceBytes(pieces);
            _SharedPayloads = shared;
            _Content = content ?? throw new ArgumentNullException(nameof(content));
        }

        /// <summary>
        /// A value of another name of the same object: the same payload, or the same content read when asked for.
        /// </summary>
        /// <returns>The value.</returns>
        internal MemoryStringValue Shared()
        {
            if (_Content != null) return new MemoryStringValue(this);
            return _Payload != null ? new MemoryStringValue(_Payload, new MemoryPayload[] { _Payload }) : new MemoryStringValue(_Length);
        }

        private MemoryStringValue(MemoryStringValue source)
        {
            _Length = source._Length;
            _ValueBytes = source._ValueBytes;
            _Content = source._Content;
            _SharedPayloads = source._SharedPayloads;
        }

        private MemoryStringValue(MemoryPayload payload, IReadOnlyList<MemoryPayload> shared)
        {
            _Payload = payload;
            _Length = payload.Length;
            _ValueBytes = MemoryAccountant.PieceBytes(1);
            _SharedPayloads = shared;
        }

        #endregion

        #region Private-Methods

        private void ComputeHashes()
        {
            using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
            {
                MemoryPayload payload = _Payload!;
                for (int i = 0; i < payload.SegmentCount; i++)
                {
                    ReadOnlySpan<byte> segment = payload.GetSegment(i).Span;
                    sha.AppendData(segment);
                    md5.AppendData(segment);
                }

                string shaText = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                string md5Text = Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
                _Md5 = md5Text;
                _Sha256 = shaText;
            }
        }

        #endregion
    }
}
