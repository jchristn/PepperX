namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One SMB lock of a file.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileSmbLock
    {
        #region Public-Members

        /// <summary>
        /// The open that holds it. An ID that is not among the opens stands for an NFS client.
        /// </summary>
        public string OpenId { get; set; } = String.Empty;

        /// <summary>
        /// First byte.
        /// </summary>
        public ulong Offset { get; set; } = 0;

        /// <summary>
        /// Bytes; 0 is an empty range.
        /// </summary>
        public ulong Length { get; set; } = 0;

        /// <summary>
        /// Exclusive.
        /// </summary>
        public bool Exclusive { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileSmbLock()
        {
        }

        #endregion
    }
}
