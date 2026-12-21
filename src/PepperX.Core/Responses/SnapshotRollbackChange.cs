namespace PepperX.Core.Responses
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;

    /// <summary>
    /// A key that a rollback would change (<see cref="SnapshotRollbackResult.Changes"/>).
    /// </summary>
    public class SnapshotRollbackChange
    {
        #region Public-Members

        /// <summary>
        /// Object key; JSON null for one that is not valid UTF-8, whose bytes are in <see cref="KeyBase64"/>.
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The key's bytes in base64 when it is not valid UTF-8, otherwise left out.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64 => RedisKeyJsonConverter.GetKeyBase64(Key);

        /// <summary>
        /// What the rollback would do to it.
        /// </summary>
        public SnapshotRollbackChangeEnum Change { get; set; } = SnapshotRollbackChangeEnum.Restore;

        #endregion
    }
}
