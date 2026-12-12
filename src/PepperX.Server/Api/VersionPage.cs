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
    /// One page of a container's versions and delete markers (Appendix: REST contract). <c>Versions</c> is the last
    /// member.
    /// </summary>
    public sealed class VersionPage
    {
        /// <summary>
        /// The prefix asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// The delimiter asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// The key marker asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// The version ID marker asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// The key marker of the next page, or null on the last page.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NextKeyMarker { get; set; } = null;

        /// <summary>
        /// The version ID marker of the next page, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NextVersionIdMarker { get; set; } = null;

        /// <summary>
        /// Entries per page.
        /// </summary>
        public int MaxResults { get; set; } = ObjectVersionEnumerationQuery.MaxPageSize;

        /// <summary>
        /// True when there is another page.
        /// </summary>
        public bool IsTruncated { get; set; } = false;

        /// <summary>
        /// Keys rolled up by the delimiter.
        /// </summary>
        public List<string> CommonPrefixes { get; set; } = new List<string>();

        /// <summary>
        /// Versions and delete markers in key order (byte order of the UTF-8 key), newest first within a key.
        /// </summary>
        public List<VersionEntry> Versions { get; set; } = new List<VersionEntry>();
    }
}
