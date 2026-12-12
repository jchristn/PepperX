namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Make a copy of one version of a structured value the key's new current version (S3_VERSIONING_PLAN.md D10,
    /// V25; REST <c>POST /object/restore</c>, S3 <c>CopyObject</c> of a version onto its own key, WebSocket
    /// <c>ObjectVersionRestore</c>, MCP <c>pepperx_object_restore</c>). The current value is retired by the
    /// versioning rules, as any write retires it.
    /// </summary>
    public sealed class ValueRestoreVersionRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The version ID to restore (a generated ID, or <c>null</c> for the null version).
        /// </summary>
        public string VersionId { get; set; } = String.Empty;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
