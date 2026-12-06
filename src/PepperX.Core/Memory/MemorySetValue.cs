namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A set of <see cref="ByteKey"/> members. Accounted bytes: the sum of member length plus 48.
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
        /// Member count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Members.Count;
            }
        }

        /// <summary>
        /// The members (read-only use).
        /// </summary>
        public IReadOnlyCollection<ByteKey> Members
        {
            get
            {
                return _Members;
            }
        }

        #endregion

        #region Private-Members

        private readonly HashSet<ByteKey> _Members = new HashSet<ByteKey>();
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
        /// Add a member.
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
        /// Remove a member.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when removed.</returns>
        public bool Remove(ByteKey member)
        {
            if (!_Members.Remove(member)) return false;
            _ValueBytes -= MemoryAccountant.SetMemberBytes(member.Length);
            return true;
        }

        /// <summary>
        /// Membership test.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when present.</returns>
        public bool Contains(ByteKey member)
        {
            return _Members.Contains(member);
        }

        #endregion
    }
}
