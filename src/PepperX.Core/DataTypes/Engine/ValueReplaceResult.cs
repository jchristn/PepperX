namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of replacing a value from an envelope.
    /// </summary>
    public sealed class ValueReplaceResult
    {
        #region Public-Members

        /// <summary>
        /// True when the envelope was empty and the key was deleted instead.
        /// </summary>
        public bool Deleted { get; set; }

        /// <summary>
        /// Extent id of the new value, or null when deleted.
        /// </summary>
        public string? ExtentId { get; set; }

        /// <summary>
        /// Version of the new value.
        /// </summary>
        public long Version { get; set; }

        /// <summary>
        /// Version ID of the new value (a generated ID in an enabled container, <c>null</c> otherwise), or null when
        /// deleted.
        /// </summary>
        public string? VersionId { get; set; }

        /// <summary>
        /// Members stored.
        /// </summary>
        public long MemberCount { get; set; }

        /// <summary>
        /// Member bytes stored.
        /// </summary>
        public long MemberBytes { get; set; }

        #endregion
    }
}
