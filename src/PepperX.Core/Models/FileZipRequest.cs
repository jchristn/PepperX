namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Read files and folders as one zip archive (<c>POST .../fs/zip</c>, archive/FILE_PROTOCOLS_PLAN.md FP28).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileZipRequest
    {
        #region Public-Members

        /// <summary>
        /// What to put in the archive, 1 to 1000 entries of one container. An empty path is the root folder: the whole container.
        /// </summary>
        public List<FileEntryReference> Entries { get; set; } = new List<FileEntryReference>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileZipRequest()
        {
        }

        #endregion
    }
}
