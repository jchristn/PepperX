namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A set of <see cref="ByteKey"/> members, plus a per-member expiry map (Unix milliseconds) for set-member
    /// expiration (D36). Accounted bytes: the sum of member length plus 48, plus 32 per member with an expiry.
    /// </summary>
    public sealed class MemorySetValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.Set;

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
        /// Member count (members whose expiry has passed count until they are removed).
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Members.Count;
            }
        }

        /// <summary>
        /// The members (read-only use; mutate through the methods so accounting stays exact).
        /// </summary>
        public IReadOnlyCollection<ByteKey> Members
        {
            get
            {
                return _Members;
            }
        }

        /// <summary>
        /// Members that carry an expiry.
        /// </summary>
        public int MemberExpiryCount
        {
            get
            {
                return _Expiries.Count;
            }
        }

        /// <summary>
        /// Members that carry an expiry, with the expiry in Unix milliseconds.
        /// </summary>
        public IReadOnlyDictionary<ByteKey, long> MemberExpiries
        {
            get
            {
                return _Expiries;
            }
        }

        /// <summary>
        /// Whether the set has held a member expiry. Redis keeps such a set in an expiry-capable encoding
        /// (<c>listpackex</c>) after the expiries are gone, and <c>OBJECT ENCODING</c> reports it the same way.
        /// </summary>
        public bool ExpiryEncoding { get; set; } = false;

        /// <summary>
        /// The largest encoding the set has held: 0 for <c>intset</c>, 1 for <c>listpack</c>, 2 for <c>hashtable</c>.
        /// Redis never converts a set back to a smaller encoding, so <c>OBJECT ENCODING</c> reports at least this
        /// (M10-06).
        /// </summary>
        public int EncodingFloor { get; set; } = 0;

        #endregion

        #region Private-Members

        private readonly HashSet<ByteKey> _Members = new HashSet<ByteKey>();
        private readonly Dictionary<ByteKey, long> _Expiries = new Dictionary<ByteKey, long>();
        private long _ValueBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty set.
        /// </summary>
        public MemorySetValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a member. An existing member keeps its expiry (as <c>SADD</c> does in Redis).
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when added.</returns>
        public bool Add(ByteKey member)
        {
            if (!_Members.Add(member)) return false;
            _ValueBytes += MemoryAccountant.SetMemberBytes(member.Length);
            return true;
        }

        /// <summary>
        /// Remove a member and its expiry.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when removed.</returns>
        public bool Remove(ByteKey member)
        {
            if (!_Members.Remove(member)) return false;
            _ValueBytes -= MemoryAccountant.SetMemberBytes(member.Length);
            if (_Expiries.Remove(member)) _ValueBytes -= MemoryAccountant.SetMemberExpiryBytes;
            return true;
        }

        /// <summary>
        /// Membership test (an expired member that is not removed yet is still found; callers that read remove
        /// expired members first).
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when present.</returns>
        public bool Contains(ByteKey member)
        {
            return _Members.Contains(member);
        }

        /// <summary>
        /// Set a member's expiry. The member must exist.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <param name="expiresAtMs">Expiry in Unix milliseconds.</param>
        /// <returns>True when the member exists.</returns>
        public bool SetMemberExpiry(ByteKey member, long expiresAtMs)
        {
            if (!_Members.Contains(member)) return false;
            if (!_Expiries.ContainsKey(member)) _ValueBytes += MemoryAccountant.SetMemberExpiryBytes;
            _Expiries[member] = expiresAtMs;
            ExpiryEncoding = true;
            return true;
        }

        /// <summary>
        /// Clear a member's expiry.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when the member had one.</returns>
        public bool ClearMemberExpiry(ByteKey member)
        {
            if (!_Expiries.Remove(member)) return false;
            _ValueBytes -= MemoryAccountant.SetMemberExpiryBytes;
            return true;
        }

        /// <summary>
        /// Read a member's expiry.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <param name="expiresAtMs">Expiry in Unix milliseconds when it has one.</param>
        /// <returns>True when the member has an expiry.</returns>
        public bool TryGetMemberExpiry(ByteKey member, out long expiresAtMs)
        {
            return _Expiries.TryGetValue(member, out expiresAtMs);
        }

        /// <summary>
        /// Remove every member whose expiry is at or before a time.
        /// </summary>
        /// <param name="nowMs">Now, in Unix milliseconds.</param>
        /// <param name="limit">Most members to remove.</param>
        /// <param name="removed">Receives the removed members, or null.</param>
        /// <returns>Members removed.</returns>
        public int RemoveExpiredMembers(long nowMs, int limit, List<ByteKey>? removed)
        {
            if (_Expiries.Count == 0 || limit <= 0) return 0;
            List<ByteKey> due = new List<ByteKey>();
            foreach (KeyValuePair<ByteKey, long> pair in _Expiries)
            {
                if (pair.Value <= nowMs)
                {
                    due.Add(pair.Key);
                    if (due.Count >= limit) break;
                }
            }

            foreach (ByteKey member in due)
            {
                Remove(member);
                removed?.Add(member);
            }

            return due.Count;
        }

        /// <summary>
        /// The earliest member expiry in Unix milliseconds, or <see cref="long.MaxValue"/> when none.
        /// </summary>
        /// <returns>Earliest expiry.</returns>
        public long EarliestMemberExpiry()
        {
            long earliest = Int64.MaxValue;
            foreach (KeyValuePair<ByteKey, long> pair in _Expiries) if (pair.Value < earliest) earliest = pair.Value;
            return earliest;
        }

        #endregion
    }
}
