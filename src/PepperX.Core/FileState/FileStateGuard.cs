namespace PepperX.Core.FileState
{
    using System;

    /// <summary>
    /// What a change sent by a server outside the cluster must match to be applied: the instance's current token and lease, the
    /// order of changes to one item, and the grace period the server believes in. Checked in the change's own transaction.
    /// </summary>
    public sealed class FileStateGuard
    {
        #region Public-Members

        /// <summary>
        /// The instance.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// SHA-256 of the instance's token.
        /// </summary>
        public byte[] TokenHash { get; }

        /// <summary>
        /// The item the change is about, or null for a change that needs no order.
        /// </summary>
        public string? Item { get; set; } = null;

        /// <summary>
        /// Place of the change among the item's changes; each must be higher than the last applied.
        /// </summary>
        public long Sequence { get; set; } = 0;

        /// <summary>
        /// Generation of the grace period the server saw (0: none), or null when the change is allowed in any.
        /// </summary>
        public long? GraceGeneration { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="instanceId">The instance.</param>
        /// <param name="tokenHash">SHA-256 of the instance's token.</param>
        /// <exception cref="ArgumentNullException">When an argument is null or empty.</exception>
        public FileStateGuard(string instanceId, byte[] tokenHash)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            InstanceId = instanceId;
            TokenHash = tokenHash ?? throw new ArgumentNullException(nameof(tokenHash));
        }

        #endregion
    }
}
