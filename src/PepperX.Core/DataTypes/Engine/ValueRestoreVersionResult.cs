namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of restoring one version of a structured value.
    /// </summary>
    public sealed class ValueRestoreVersionResult
    {
        #region Public-Members

        /// <summary>
        /// True when the key has an object version with the ID (not a delete marker).
        /// </summary>
        public bool Found { get; set; }

        /// <summary>
        /// The version's value type. A <see cref="ValueTypeEnum.String"/> version is not restored by the engine
        /// (strings restore through the object write path); <see cref="Restored"/> is false then.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; }

        /// <summary>
        /// True when a new current version was written.
        /// </summary>
        public bool Restored { get; set; }

        /// <summary>
        /// Extent id of the new current version, or null.
        /// </summary>
        public string? ExtentId { get; set; }

        /// <summary>
        /// Version ID of the new current version, or null.
        /// </summary>
        public string? VersionId { get; set; }

        /// <summary>
        /// Change counter of the new current version.
        /// </summary>
        public long Version { get; set; }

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
