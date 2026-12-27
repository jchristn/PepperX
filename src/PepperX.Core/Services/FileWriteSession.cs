namespace PepperX.Core.Services
{
    using System.Diagnostics;

    /// <summary>
    /// A write session of one object on one controller (archive/FILE_PROTOCOLS_PLAN.md FP2.8, docs/MULTIPROTOCOL_STORAGE_LAYOUT.md
    /// 4.13, OQ14): in a versioned container its first commit adds a version and its later commits replace that version, so
    /// one save is one version. It ends when the last open handle closes, or, with no handle open (NFSv3), after
    /// <c>Files.WriteBackMaxAgeMs</c> without a write. Access is under the object's gate.
    /// </summary>
    internal sealed class FileWriteSession
    {
        #region Internal-Members

        /// <summary>
        /// The version the session's first commit made, or null before it.
        /// </summary>
        internal string? VersionId { get; set; } = null;

        /// <summary>
        /// Open handles (NFSv4 opens, SMB handles) on the object at this controller.
        /// </summary>
        internal int OpenCount { get; set; } = 0;

        /// <summary>
        /// <see cref="Stopwatch.GetTimestamp"/> of the session's last write or commit.
        /// </summary>
        internal long LastActivity { get; set; } = Stopwatch.GetTimestamp();

        /// <summary>
        /// Milliseconds since the last write or commit.
        /// </summary>
        internal long IdleMs
        {
            get
            {
                return (long)Stopwatch.GetElapsedTime(LastActivity).TotalMilliseconds;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal FileWriteSession()
        {
        }

        #endregion
    }
}
