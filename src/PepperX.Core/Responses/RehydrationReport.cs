namespace PepperX.Core.Responses
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Outcome of a rehydration run.
    /// </summary>
    public class RehydrationReport
    {
        #region Public-Members

        /// <summary>
        /// Mode the run executed in.
        /// </summary>
        public RehydrationModeEnum Mode { get; set; } = RehydrationModeEnum.Verify;

        /// <summary>
        /// Whether the run completed without error.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Number of containers discovered in storage.
        /// </summary>
        public long ContainersDiscovered { get; set; } = 0;

        /// <summary>
        /// Number of extents discovered in storage.
        /// </summary>
        public long ExtentsDiscovered { get; set; } = 0;

        /// <summary>
        /// Number of function libraries discovered in storage.
        /// </summary>
        public long FunctionLibrariesDiscovered { get; set; } = 0;

        /// <summary>
        /// Number of function libraries put back into the database. Those of a script scope that it knows are left alone.
        /// </summary>
        public long FunctionLibrariesRestored { get; set; } = 0;

        /// <summary>
        /// Container snapshots registered from their manifests (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN8). Their files are kept
        /// as snapshot-only rows, never brought back as live objects.
        /// </summary>
        public long SnapshotsRestored { get; set; } = 0;

        /// <summary>
        /// Objects and versions that snapshots have in their manifests and that could not be given back to them (archive/FILE_PROTOCOLS_PLAN.md
        /// FP26), of the snapshots this run registered and of those an earlier run did. Each has a line in <see cref="Drift"/> with the
        /// snapshot, the key, and the reason. A later run adds what storage has by then.
        /// </summary>
        public long SnapshotObjectsMissing { get; set; } = 0;

        /// <summary>
        /// Objects and versions that this run added to snapshots an earlier run had registered without them.
        /// </summary>
        public long SnapshotObjectsAdded { get; set; } = 0;

        /// <summary>
        /// Number of database rows added.
        /// </summary>
        public long RowsAdded { get; set; } = 0;

        /// <summary>
        /// Number of database rows removed.
        /// </summary>
        public long RowsRemoved { get; set; } = 0;

        /// <summary>
        /// Extents found in storage, absent from the database, whose expiry (from the extent header, or from
        /// its expiry sidecar when the expiry was changed after the write, or the object was deleted while a
        /// backup kept its file) had already passed. They are not restored, so an expired object never comes
        /// back. Since v0.2.0 (D37) their files are kept and counted in <see cref="UnreferencedFiles"/>, never
        /// deleted: the name is kept for compatibility.
        /// </summary>
        public long ExpiredRemoved { get; set; } = 0;

        /// <summary>
        /// Extent files no database row names after the run (D37): files a Verify run would adopt, expired files,
        /// and files that conflict with a row the database has. They are never deleted.
        /// </summary>
        public long UnreferencedFiles { get; set; } = 0;

        /// <summary>
        /// Payload bytes of the unreferenced files (from their headers).
        /// </summary>
        public long UnreferencedBytes { get; set; } = 0;

        /// <summary>
        /// Locations of unreferenced files, up to 1,000. Never null.
        /// </summary>
        public List<string> UnreferencedLocations
        {
            get
            {
                return _UnreferencedLocations;
            }
            set
            {
                _UnreferencedLocations = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Structured values (Durable mode) restored from version 2 snapshots, included in <see cref="RowsAdded"/>.
        /// </summary>
        public long StructuredRestored { get; set; } = 0;

        /// <summary>
        /// Structured values (Durable mode) whose snapshot is older than their last change, or missing. The
        /// database rows are current; a rebuild from storage alone would restore these as of their snapshot.
        /// </summary>
        public long StaleSnapshots { get; set; } = 0;

        /// <summary>
        /// Object manifest segments read (archive/FILE_PROTOCOLS_PLAN.md FP1.5).
        /// </summary>
        public long ManifestSegmentsRead { get; set; } = 0;

        /// <summary>
        /// Object versions (inline content and piece lists) restored from manifest records.
        /// </summary>
        public long ManifestVersionsRestored { get; set; } = 0;

        /// <summary>
        /// Objects given the key of their last rename record (archive/FILE_PROTOCOLS_PLAN.md FP3.12).
        /// </summary>
        public long ManifestRenamesApplied { get; set; } = 0;

        /// <summary>
        /// Names given back to hard-linked files from their manifest records (archive/FILE_PROTOCOLS_PLAN.md FP4.10). The first name of a
        /// file, which comes back with the file, is not counted.
        /// </summary>
        public long HardLinksRestored { get; set; } = 0;

        /// <summary>
        /// Rows given new object IDs because a file written before 0.7.0 got an ID another object's file names.
        /// </summary>
        public long ObjectIdsRepaired { get; set; } = 0;

        /// <summary>
        /// Human-readable descriptions of drift found (for verify mode) or reconciled. Never null.
        /// </summary>
        public List<string> Drift
        {
            get
            {
                return _Drift;
            }
            set
            {
                _Drift = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Total run duration in milliseconds.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        #endregion

        #region Private-Members

        private List<string> _Drift = new List<string>();
        private List<string> _UnreferencedLocations = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rehydration report.
        /// </summary>
        public RehydrationReport()
        {
        }

        #endregion

        /// <summary>
        /// Every extent in <see cref="UnreferencedFiles"/>, which <see cref="UnreferencedLocations"/> may cut short.
        /// </summary>
        internal List<string> UnreferencedExtentIds { get; } = new List<string>();
    }
}
