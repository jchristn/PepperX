namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The compare-and-write condition of a conditional write or delete (S3_IMPROVEMENTS_PLAN.md S13.1), checked under the
    /// key lock in the same transaction as the commit (Durable) or under the key's stripe lock (Memory): the key must
    /// still have no live current object (<see cref="Absent"/>), or its live current object must still be the one the
    /// request's <c>If-Match</c> was evaluated against (<see cref="Current"/>: the extent ID and change counter that were
    /// read). When it no longer holds, the write fails with <see cref="Exceptions.ConditionalWriteConflictException"/>
    /// and commits nothing. Comparing the object's identity, rather than computing its ETag again under the lock, keeps
    /// the check cheap and exact for structured values, whose ETag is that of a rendered envelope: any change since the
    /// evaluation (an overwrite, a member change, a tag change) is a conflict.
    /// </summary>
    public sealed class ObjectWriteCondition
    {
        #region Public-Members

        /// <summary>
        /// True when the key must have no live current object (<c>If-None-Match: *</c>).
        /// </summary>
        public bool RequireAbsent { get; }

        /// <summary>
        /// Extent ID the key's live current object must have, or null with <see cref="RequireAbsent"/>.
        /// </summary>
        public string? ExtentId { get; }

        /// <summary>
        /// Change counter (<see cref="Extent.Version"/>) the key's live current object must have.
        /// </summary>
        public long Version { get; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// The container the condition was evaluated in (S31.4), so the write it is passed to does not read the
        /// container again. Null when the condition was built without one.
        /// </summary>
        internal Container? ResolvedIn { get; set; }

        #endregion

        #region Constructors-and-Factories

        private ObjectWriteCondition(bool requireAbsent, string? extentId, long version)
        {
            RequireAbsent = requireAbsent;
            ExtentId = extentId;
            Version = version;
        }

        /// <summary>
        /// The key must have no live current object (an expired one and a delete marker count as none).
        /// </summary>
        /// <returns>Condition.</returns>
        public static ObjectWriteCondition Absent()
        {
            return new ObjectWriteCondition(true, null, 0);
        }

        /// <summary>
        /// The key's live current object must be this one, unchanged.
        /// </summary>
        /// <param name="extentId">Extent ID.</param>
        /// <param name="version">Change counter.</param>
        /// <returns>Condition.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="extentId"/> is null or empty.</exception>
        public static ObjectWriteCondition Current(string extentId, long version)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            return new ObjectWriteCondition(false, extentId, version);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the condition holds for the key's live current object as read under the lock.
        /// </summary>
        /// <param name="currentExtentId">Extent ID of the live current object, or null when the key has none.</param>
        /// <param name="currentVersion">Its change counter (ignored when there is none).</param>
        /// <returns>True when the write may commit.</returns>
        public bool IsSatisfiedBy(string? currentExtentId, long currentVersion)
        {
            if (RequireAbsent) return currentExtentId == null;
            return currentExtentId != null
                && String.Equals(currentExtentId, ExtentId, StringComparison.Ordinal)
                && currentVersion == Version;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return RequireAbsent ? "absent" : "current " + ExtentId + "@" + Version;
        }

        #endregion
    }
}
