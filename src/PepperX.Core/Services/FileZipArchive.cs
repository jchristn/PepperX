namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// A zip archive that can be written (archive/FILE_PROTOCOLS_PLAN.md FP28): what goes into it was found.
    /// </summary>
    public sealed class FileZipArchive
    {
        #region Public-Members

        /// <summary>
        /// File name for the archive: of the one file or folder in it, or of the container.
        /// </summary>
        public string FileName { get; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Container.
        /// </summary>
        internal Container Container { get; }

        /// <summary>
        /// What goes into it.
        /// </summary>
        internal List<FsEntry> Entries { get; }

        /// <summary>
        /// Share mode header of the request, or null.
        /// </summary>
        internal string? ShareClient { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entries">What goes into it.</param>
        /// <param name="fileName">File name.</param>
        /// <param name="shareClient">Share mode header of the request, or null.</param>
        internal FileZipArchive(Container container, List<FsEntry> entries, string fileName, string? shareClient)
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
            Entries = entries ?? throw new ArgumentNullException(nameof(entries));
            FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
            ShareClient = shareClient;
        }

        #endregion
    }
}
