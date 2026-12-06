namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The Durable-mode member byte formula: the raw bytes a member holds, which <c>extents.member_bytes</c>
    /// (and therefore <c>size_bytes</c> and the container byte counter) sums. Every writer of member rows uses
    /// these so the counters stay exact. This type is thread-safe.
    /// </summary>
    public static class PostgresqlMemberBytes
    {
        #region Public-Methods

        /// <summary>
        /// Bytes of a hash field: field length plus value length.
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="value">Value.</param>
        /// <returns>Bytes.</returns>
        public static long HashField(byte[] field, byte[] value)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (value == null) throw new ArgumentNullException(nameof(value));
            return (long)field.Length + value.Length;
        }

        /// <summary>
        /// Bytes of a list element: its length.
        /// </summary>
        /// <param name="value">Element.</param>
        /// <returns>Bytes.</returns>
        public static long ListElement(byte[] value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            return value.Length;
        }

        /// <summary>
        /// Bytes of a set member: its length.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>Bytes.</returns>
        public static long SetMember(byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            return member.Length;
        }

        /// <summary>
        /// Bytes of a sorted-set member: its length plus 8 for the score.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>Bytes.</returns>
        public static long SortedSetMember(byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            return (long)member.Length + 8;
        }

        /// <summary>
        /// Bytes of a stream entry: 16 for the id plus every field and value length.
        /// </summary>
        /// <param name="fields">Field and value list.</param>
        /// <returns>Bytes.</returns>
        public static long StreamEntry(IReadOnlyList<byte[]> fields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            long total = 16;
            for (int i = 0; i < fields.Count; i++) total += fields[i].Length;
            return total;
        }

        #endregion
    }
}
