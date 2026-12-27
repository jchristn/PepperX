namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A key the 0.7.0 migration renamed because it could not be a file path (archive/FILE_PROTOCOLS_PLAN.md F20).
    /// </summary>
    public class KeyRename
    {
        /// <summary>
        /// Identifier, prefixed <c>kre_</c>.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Container name, or empty when the container is gone.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// The object the key named, or null when it was not known.
        /// </summary>
        public long? ObjectId { get; set; } = null;

        /// <summary>
        /// The old key as text, or null when it is not valid UTF-8 or holds a NUL byte; see <see cref="OldKeyBase64"/>.
        /// </summary>
        public string? OldKey { get; set; } = null;

        /// <summary>
        /// The old key's bytes in base64, set when <see cref="OldKey"/> is null.
        /// </summary>
        public string? OldKeyBase64 { get; set; } = null;

        /// <summary>
        /// The key the object has now.
        /// </summary>
        public string NewKey { get; set; } = String.Empty;

        /// <summary>
        /// The rule that renamed it.
        /// </summary>
        public KeyRenameRuleEnum Rule { get; set; } = KeyRenameRuleEnum.EmptySegment;

        /// <summary>
        /// When the migration renamed it, UTC.
        /// </summary>
        public DateTime RenamedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public KeyRename()
        {
        }
    }
}
