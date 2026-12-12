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
    /// A version listing request (<c>POST .../versions/enumerate</c>, the WebSocket <c>ObjectVersionList</c> body).
    /// </summary>
    public sealed class VersionListRequest
    {
        /// <summary>
        /// Only keys that start with this prefix.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// Roll keys up to the first occurrence of this delimiter after the prefix into <c>CommonPrefixes</c>.
        /// </summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// Start after this key (the previous page's <c>NextKeyMarker</c>).
        /// </summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// With <see cref="KeyMarker"/>, start after this version of that key (the previous page's
        /// <c>NextVersionIdMarker</c>).
        /// </summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// Versions and common prefixes per page, 1 to 1000; default 1000.
        /// </summary>
        public int? MaxResults { get; set; } = null;

        /// <summary>
        /// Convert to the engine query.
        /// </summary>
        /// <returns>The query.</returns>
        /// <exception cref="ArgumentException">MaxResults is out of range, or VersionIdMarker is given without KeyMarker.</exception>
        public ObjectVersionEnumerationQuery ToQuery()
        {
            if (MaxResults.HasValue && (MaxResults.Value < 1 || MaxResults.Value > ObjectVersionEnumerationQuery.MaxPageSize))
                throw new ArgumentException("MaxResults must be from 1 to " + ObjectVersionEnumerationQuery.MaxPageSize + ".");
            if (!String.IsNullOrEmpty(VersionIdMarker) && String.IsNullOrEmpty(KeyMarker))
                throw new ArgumentException("VersionIdMarker needs KeyMarker.");
            ObjectVersionEnumerationQuery query = new ObjectVersionEnumerationQuery
            {
                Prefix = String.IsNullOrEmpty(Prefix) ? null : Prefix,
                Delimiter = String.IsNullOrEmpty(Delimiter) ? null : Delimiter,
                KeyMarker = String.IsNullOrEmpty(KeyMarker) ? null : KeyMarker,
                VersionIdMarker = String.IsNullOrEmpty(VersionIdMarker) ? null : VersionIdMarker
            };
            if (MaxResults.HasValue) query.MaxResults = MaxResults.Value;
            return query;
        }
    }
}
