namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A hash: field to value over <see cref="ByteKey"/>, plus a per-field expiry map (Unix milliseconds) for
    /// hash field expiration. Accounted bytes: the sum of field length plus value length plus 64, plus 32 per
    /// field with an expiry.
    /// </summary>
    public sealed class MemoryHashValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.Hash;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return _ValueBytes;
            }
        }

        /// <summary>
        /// Field count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Fields.Count;
            }
        }

        /// <summary>
        /// Fields that carry an expiry.
        /// </summary>
        public int FieldExpiryCount
        {
            get
            {
                return _Expiries != null ? _Expiries.Count : 0;
            }
        }

        /// <summary>
        /// Whether the hash has the <c>hashtable</c> encoding: it once held more than
        /// <see cref="ListpackEntries"/> fields or a field or value longer than <see cref="ListpackValueBytes"/>
        /// bytes. Like Redis, a hash never goes back to <c>listpack</c> once converted. While it is a listpack,
        /// <see cref="Fields"/> enumerates in insertion order (an overwrite keeps the field's place), as Redis's
        /// listpack does.
        /// </summary>
        public bool IsHashtable
        {
            get
            {
                return _Hashtable;
            }
        }

        /// <summary>
        /// Redis's <c>hash-max-listpack-entries</c> default (512 in Redis 8).
        /// </summary>
        public static int ListpackEntries
        {
            get
            {
                return _ListpackEntries;
            }
        }

        /// <summary>
        /// Redis's <c>hash-max-listpack-value</c> default (64).
        /// </summary>
        public static int ListpackValueBytes
        {
            get
            {
                return _ListpackValueBytes;
            }
        }

        /// <summary>
        /// The fields (read-only use; mutate through the methods so accounting stays exact).
        /// </summary>
        public IReadOnlyDictionary<ByteKey, byte[]> Fields
        {
            get
            {
                return _Fields;
            }
        }

        /// <summary>
        /// Fields that carry an expiry, with the expiry in Unix milliseconds.
        /// </summary>
        public IReadOnlyDictionary<ByteKey, long> FieldExpiries
        {
            get
            {
                return (IReadOnlyDictionary<ByteKey, long>?)_Expiries ?? _NoExpiries;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _ListpackEntries = 512;
        private static readonly int _ListpackValueBytes = 64;

        private Dictionary<ByteKey, byte[]> _Fields = new Dictionary<ByteKey, byte[]>();
        private bool _Hashtable = false;
        private bool _Holes = false;
        // Allocated with the first field expiry: most hashes never have one, and an empty dictionary per hash was
        // 80 bytes of every indexed document (a million-document search dataset).
        private Dictionary<ByteKey, long>? _Expiries = null;
        private static readonly IReadOnlyDictionary<ByteKey, long> _NoExpiries = new Dictionary<ByteKey, long>();
        private long _ValueBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty hash.
        /// </summary>
        public MemoryHashValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set a field. Replacing a field's value keeps its expiry; callers that must clear it (as HSET does in
        /// Redis) call <see cref="ClearFieldExpiry"/>.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="value">Value (owned by the hash afterwards).</param>
        /// <returns>True when the field is new.</returns>
        public bool Set(ByteKey field, byte[] value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (!_Hashtable && (field.Length > _ListpackValueBytes || value.Length > _ListpackValueBytes)) _Hashtable = true;
            byte[]? existing;
            if (_Fields.TryGetValue(field, out existing))
            {
                _ValueBytes += value.Length - existing.Length;
                _Fields[field] = value;
                return false;
            }

            // A removal leaves a free slot the dictionary reuses on the next insert, which would put the new field
            // in the removed one's place; a listpack appends it, so close the gaps first.
            if (_Holes && !_Hashtable) Compact();
            _Fields[field] = value;
            _ValueBytes += MemoryAccountant.HashFieldBytes(field.Length, value.Length);
            if (_Fields.Count > _ListpackEntries) _Hashtable = true;
            return true;
        }

        /// <summary>
        /// Give the hash the <c>hashtable</c> encoding (a copy of a converted hash keeps it).
        /// </summary>
        public void MarkHashtable()
        {
            _Hashtable = true;
        }

        /// <summary>
        /// Read a field.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="value">Value when found.</param>
        /// <returns>True when found.</returns>
        public bool TryGet(ByteKey field, out byte[] value)
        {
            byte[]? found;
            bool ok = _Fields.TryGetValue(field, out found);
            value = found ?? Array.Empty<byte>();
            return ok;
        }

        /// <summary>
        /// Remove a field and its expiry.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <returns>True when removed.</returns>
        public bool Remove(ByteKey field)
        {
            byte[]? existing;
            if (!_Fields.TryGetValue(field, out existing)) return false;
            _Fields.Remove(field);
            _Holes = true;
            _ValueBytes -= MemoryAccountant.HashFieldBytes(field.Length, existing.Length);
            if (_Expiries != null && _Expiries.Remove(field)) _ValueBytes -= MemoryAccountant.HashFieldExpiryBytes;
            return true;
        }

        /// <summary>
        /// Set a field's expiry. The field must exist.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="expiresAtMs">Expiry in Unix milliseconds.</param>
        /// <returns>True when the field exists.</returns>
        public bool SetFieldExpiry(ByteKey field, long expiresAtMs)
        {
            if (!_Fields.ContainsKey(field)) return false;
            if (_Expiries == null) _Expiries = new Dictionary<ByteKey, long>();
            if (!_Expiries.ContainsKey(field)) _ValueBytes += MemoryAccountant.HashFieldExpiryBytes;
            _Expiries[field] = expiresAtMs;
            return true;
        }

        /// <summary>
        /// Clear a field's expiry.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <returns>True when the field had one.</returns>
        public bool ClearFieldExpiry(ByteKey field)
        {
            if (_Expiries == null || !_Expiries.Remove(field)) return false;
            _ValueBytes -= MemoryAccountant.HashFieldExpiryBytes;
            return true;
        }

        /// <summary>
        /// Read a field's expiry.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="expiresAtMs">Expiry in Unix milliseconds when it has one.</param>
        /// <returns>True when the field has an expiry.</returns>
        public bool TryGetFieldExpiry(ByteKey field, out long expiresAtMs)
        {
            if (_Expiries == null)
            {
                expiresAtMs = 0;
                return false;
            }
            return _Expiries.TryGetValue(field, out expiresAtMs);
        }

        /// <summary>
        /// Remove every field whose expiry is at or before a time.
        /// </summary>
        /// <param name="nowMs">Now, in Unix milliseconds.</param>
        /// <param name="limit">Most fields to remove.</param>
        /// <param name="removed">Receives the removed fields, or null.</param>
        /// <returns>Fields removed.</returns>
        public int RemoveExpiredFields(long nowMs, int limit, List<ByteKey>? removed)
        {
            if (_Expiries == null || _Expiries.Count == 0 || limit <= 0) return 0;
            List<ByteKey> due = new List<ByteKey>();
            foreach (KeyValuePair<ByteKey, long> pair in _Expiries)
            {
                if (pair.Value <= nowMs)
                {
                    due.Add(pair.Key);
                    if (due.Count >= limit) break;
                }
            }

            foreach (ByteKey field in due)
            {
                Remove(field);
                removed?.Add(field);
            }

            return due.Count;
        }

        /// <summary>
        /// The earliest field expiry in Unix milliseconds, or <see cref="long.MaxValue"/> when none.
        /// </summary>
        /// <returns>Earliest expiry.</returns>
        public long EarliestFieldExpiry()
        {
            long earliest = Int64.MaxValue;
            if (_Expiries == null) return earliest;
            foreach (KeyValuePair<ByteKey, long> pair in _Expiries) if (pair.Value < earliest) earliest = pair.Value;
            return earliest;
        }

        #endregion

        #region Private-Methods

        private void Compact()
        {
            Dictionary<ByteKey, byte[]> compact = new Dictionary<ByteKey, byte[]>(_Fields.Count + 1);
            foreach (KeyValuePair<ByteKey, byte[]> pair in _Fields) compact.Add(pair.Key, pair.Value);
            _Fields = compact;
            _Holes = false;
        }

        #endregion
    }
}
