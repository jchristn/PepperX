namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

    /// <summary>
    /// The answer to a restore: version <see cref="SourceVersionId"/> of <see cref="Key"/> was copied to the new current
    /// version <see cref="VersionId"/>.
    /// </summary>
    public sealed class RestoreVersionResult
    {
        /// <summary>
        /// Object key; JSON null for a key that is not valid UTF-8 (see <see cref="KeyBase64"/>).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The key's bytes in base64 when the key is not valid UTF-8; absent otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// The version copied.
        /// </summary>
        public string SourceVersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// The new current version.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// Build a result.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="sourceVersionId">Version copied.</param>
        /// <param name="versionId">New version.</param>
        /// <returns>Result.</returns>
        public static RestoreVersionResult Create(string key, string sourceVersionId, string versionId)
        {
            return new RestoreVersionResult
            {
                Key = key,
                KeyBase64 = RedisKeyJsonConverter.GetKeyBase64(key),
                SourceVersionId = sourceVersionId,
                VersionId = String.IsNullOrEmpty(versionId) ? Constants.NullVersionId : versionId
            };
        }
    }
}
