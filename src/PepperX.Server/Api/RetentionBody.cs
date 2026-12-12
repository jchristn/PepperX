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
    /// A container's version retention, as <c>GET</c> and <c>PUT /v1.0/containers/{container}/retention</c> carry it. A
    /// <c>PUT</c> replaces all three values; null clears a number.
    /// </summary>
    public sealed class RetentionBody
    {
        /// <summary>
        /// Days after which a noncurrent version is removed (1 to 36500), or null for never.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>
        /// Newest noncurrent versions of each key always kept (1 to 100), or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>
        /// Remove a delete marker that is the only remaining version of its key.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// The retention of a container.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>The body.</returns>
        public static RetentionBody From(ContainerResponse container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            return new RetentionBody
            {
                NoncurrentVersionExpirationDays = container.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = container.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = container.ExpiredObjectDeleteMarkerCleanup
            };
        }

        /// <summary>
        /// Validate and convert to the stored settings.
        /// </summary>
        /// <returns>Settings.</returns>
        /// <exception cref="ArgumentException">A value is out of range.</exception>
        public ContainerRetentionSettings ToSettings()
        {
            if (NoncurrentVersionExpirationDays.HasValue
                && (NoncurrentVersionExpirationDays.Value < ContainerRetentionSettings.MinNoncurrentVersionExpirationDays || NoncurrentVersionExpirationDays.Value > ContainerRetentionSettings.MaxNoncurrentVersionExpirationDays))
                throw new ArgumentException("NoncurrentVersionExpirationDays must be from " + ContainerRetentionSettings.MinNoncurrentVersionExpirationDays + " to " + ContainerRetentionSettings.MaxNoncurrentVersionExpirationDays + ", or null.");
            if (NewerNoncurrentVersions.HasValue
                && (NewerNoncurrentVersions.Value < ContainerRetentionSettings.MinNewerNoncurrentVersions || NewerNoncurrentVersions.Value > ContainerRetentionSettings.MaxNewerNoncurrentVersions))
                throw new ArgumentException("NewerNoncurrentVersions must be from " + ContainerRetentionSettings.MinNewerNoncurrentVersions + " to " + ContainerRetentionSettings.MaxNewerNoncurrentVersions + ", or null.");
            return new ContainerRetentionSettings
            {
                NoncurrentVersionExpirationDays = NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = ExpiredObjectDeleteMarkerCleanup
            };
        }
    }
}
