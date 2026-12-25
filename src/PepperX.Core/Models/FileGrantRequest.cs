namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Ask for a caching grant (<c>POST .../fs/state/grants</c>, internal). Granted only when no conflicting state exists on any node.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileGrantRequest
    {
        #region Public-Members

        /// <summary>
        /// The file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Registered client.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Kind of grant.
        /// </summary>
        public FileGrantKindEnum Kind { get; set; } = FileGrantKindEnum.ReadDelegation;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileGrantRequest()
        {
        }

        #endregion
    }
}
