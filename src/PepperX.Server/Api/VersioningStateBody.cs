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
    /// A container's versioning state, as <c>GET</c> and <c>PUT /v1.0/containers/{container}/versioning</c> carry it.
    /// </summary>
    public sealed class VersioningStateBody
    {
        /// <summary>
        /// <c>Unversioned</c>, <c>Enabled</c>, or <c>Suspended</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? State { get; set; } = null;

        /// <summary>
        /// The state of a container.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>The body.</returns>
        public static VersioningStateBody From(ContainerResponse container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            return new VersioningStateBody { State = container.VersioningState.ToString() };
        }
    }
}
