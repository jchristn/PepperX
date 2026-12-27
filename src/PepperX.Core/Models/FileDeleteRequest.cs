namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Delete files, links, and folders with everything in them (<c>POST .../fs/delete</c>, archive/FILE_PROTOCOLS_PLAN.md FP28).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileDeleteRequest
    {
        #region Public-Members

        /// <summary>
        /// What to delete, 1 to 1000 entries of one container. An entry inside a folder that is also named goes with the folder.
        /// </summary>
        public List<FileEntryReference> Entries { get; set; } = new List<FileEntryReference>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileDeleteRequest()
        {
        }

        #endregion
    }
}
