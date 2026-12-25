namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Record an open with share modes (<c>POST .../fs/state/opens</c>, internal).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileOpenRequest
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
        /// Open owner within the client, or null for ClientId.
        /// </summary>
        public string? Owner { get; set; } = null;

        /// <summary>
        /// Access asked for.
        /// </summary>
        public FileShareModeEnum Access { get; set; } = FileShareModeEnum.Read;

        /// <summary>
        /// Access denied to every other open.
        /// </summary>
        public FileShareModeEnum Deny { get; set; } = FileShareModeEnum.None;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileOpenRequest()
        {
        }

        #endregion
    }
}
