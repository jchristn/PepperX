namespace PepperX.Core.Events
{
    using System;

    /// <summary>
    /// A committed change as <see cref="ObjectChangeFeed"/> delivers it. Immutable.
    /// </summary>
    internal sealed class ObjectChange
    {
        #region Internal-Members

        /// <summary>
        /// The event.
        /// </summary>
        internal ObjectEvent Event { get; }

        /// <summary>
        /// Whether this controller made the change.
        /// </summary>
        internal bool IsLocal { get; }

        /// <summary>
        /// The SMB share whose clients already know of the change (<see cref="ChangeOrigin.SmbShareId"/>), or null. Always null for
        /// a change of another controller.
        /// </summary>
        internal string? SmbShareId { get; }

        /// <summary>
        /// What the feed's capture function returned for a local change, or null.
        /// </summary>
        internal object? Captured { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="evt">Event.</param>
        /// <param name="isLocal">Whether this controller made the change.</param>
        /// <param name="smbShareId">Share whose clients already know, or null.</param>
        /// <param name="captured">What the capture function returned, or null.</param>
        internal ObjectChange(ObjectEvent evt, bool isLocal, string? smbShareId, object? captured)
        {
            Event = evt ?? throw new ArgumentNullException(nameof(evt));
            IsLocal = isLocal;
            SmbShareId = smbShareId;
            Captured = captured;
        }

        #endregion
    }
}
