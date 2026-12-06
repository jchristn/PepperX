namespace PepperX.Core.Memory
{
    using System;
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
                return _Payload;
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
        /// Length in bytes.
        /// </summary>
        public long Length
        {
            get
            {
                return _Length;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryPayload? _Payload;
        private readonly MemoryPayloadRecord? _Record;
        private readonly long _Length;
        private readonly long _ValueBytes;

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
            _ValueBytes = MemoryAccountant.StringValueBytes(payload.Length, payload.SegmentCount);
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

        #endregion
    }
}
