namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Release one open file or lock (<see cref="Id"/>), or everything a client holds (<see cref="ClientId"/>). Exactly one of the two.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileHoldReleaseRequest
    {
        #region Public-Members

        /// <summary>
        /// <see cref="FileHold.Id"/> of what to release.
        /// </summary>
        public string? Id { get; set; } = null;

        /// <summary>
        /// <see cref="FileHold.ClientId"/> of the client whose opens and locks to release.
        /// </summary>
        public string? ClientId { get; set; } = null;

        /// <summary>
        /// Release only what is in these containers, by name; null for every container. With <see cref="Id"/>, one that is elsewhere is
        /// not found.
        /// </summary>
        public List<string>? Containers { get; set; } = null;

        /// <summary>
        /// Who asks and why, for the log; up to 256 characters.
        /// </summary>
        public string? Reason { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldReleaseRequest()
        {
        }

        #endregion
    }
}
