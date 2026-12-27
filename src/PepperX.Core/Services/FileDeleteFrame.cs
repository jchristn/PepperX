namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// One folder that a delete is going through (FP28), and how far it is in it.
    /// </summary>
    internal sealed class FileDeleteFrame
    {
        #region Internal-Members

        /// <summary>
        /// Folder path.
        /// </summary>
        internal string Path { get; }

        /// <summary>
        /// Last name dealt with, or null at the start: the next page begins after it.
        /// </summary>
        internal string? After { get; set; }

        /// <summary>
        /// Whether this is the second time through, for names written after the first had passed them.
        /// </summary>
        internal bool Again { get; set; }

        /// <summary>
        /// The page of names being dealt with; null before the first.
        /// </summary>
        internal List<FsEntry>? Names { get; set; } = null;

        /// <summary>
        /// Position in <see cref="Names"/>.
        /// </summary>
        internal int Next { get; set; } = 0;

        /// <summary>
        /// Whether there may be names after <see cref="Names"/>.
        /// </summary>
        internal bool More { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="path">Folder path.</param>
        /// <param name="after">Last name dealt with, or null.</param>
        /// <param name="again">Whether this is the second time through.</param>
        internal FileDeleteFrame(string path, string? after, bool again)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            After = after;
            Again = again;
        }

        #endregion
    }
}
