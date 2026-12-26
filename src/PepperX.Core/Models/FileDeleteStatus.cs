namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// How far a delete of files and folders is, and what it left (<c>POST .../fs/delete</c>, <c>GET .../fs/delete/{jobId}</c>).
    /// </summary>
    public class FileDeleteStatus
    {
        #region Public-Members

        /// <summary>
        /// The delete's job, which <c>GET .../fs/delete/{jobId}</c> reads and <c>DELETE</c> stops.
        /// </summary>
        public string JobId { get; set; } = String.Empty;

        /// <summary>
        /// <c>Queued</c> and <c>Running</c>: it goes on by itself. <c>Completed</c>: it went through everything; see <see cref="Failed"/>. <c>Cancelled</c>: it was stopped. <c>Failed</c>: it gave up; see <see cref="Error"/>.
        /// </summary>
        public JobStateEnum State { get; set; } = JobStateEnum.Queued;

        /// <summary>
        /// Whether it was asked to stop and has not yet.
        /// </summary>
        public bool CancelRequested { get; set; } = false;

        /// <summary>
        /// Names deleted so far: files, links, and folders.
        /// </summary>
        public long Deleted { get; set; } = 0;

        /// <summary>
        /// Names that could not be deleted and were left. Folders that stay only because of them are not counted.
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// The first 100 of them.
        /// </summary>
        public List<FileDeleteFailure> Failures { get; set; } = new List<FileDeleteFailure>();

        /// <summary>
        /// Why the last attempt of a step failed, when one did.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// When it was asked for.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When it ended, or null.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileDeleteStatus()
        {
        }

        #endregion
    }
}
