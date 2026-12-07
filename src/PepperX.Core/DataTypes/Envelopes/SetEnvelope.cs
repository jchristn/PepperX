namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A set: members in member-byte order, and the expiries of the members that have one (D36).
    /// </summary>
    public sealed class SetEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.Set;

        /// <summary>
        /// Members.
        /// </summary>
        public List<byte[]> Members { get; set; } = new List<byte[]>();

        /// <summary>
        /// Expiries of members that have one (<c>MemberExpiresUtc</c> in JSON), each naming a member of
        /// <see cref="Members"/>. Empty when no member has an expiry.
        /// </summary>
        public List<SetMemberExpiry> MemberExpiries { get; set; } = new List<SetMemberExpiry>();

        /// <inheritdoc />
        public override long PresentCount() => Members.Count;

        /// <summary>
        /// The expiry of a member, or null.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <returns>Expiry, UTC, or null.</returns>
        public DateTime? GetExpiry(byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            foreach (SetMemberExpiry e in MemberExpiries)
            {
                if (e.Member.AsSpan().SequenceEqual(member)) return e.ExpiresUtc;
            }
            return null;
        }

        /// <summary>
        /// The member expiries keyed by member, for lookups over many members.
        /// </summary>
        /// <returns>Expiries by member bytes.</returns>
        public Dictionary<byte[], DateTime> ExpiryIndex()
        {
            Dictionary<byte[], DateTime> index = new Dictionary<byte[], DateTime>(MemberExpiries.Count, ByteOrder.Instance);
            foreach (SetMemberExpiry e in MemberExpiries) index[e.Member] = e.ExpiresUtc;
            return index;
        }
    }
}
