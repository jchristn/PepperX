namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// What an ownership record is about (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>): a node snapshot
    /// (<c>snapshotownership</c>) or a node backup (<c>backupownership</c>).
    /// </summary>
    public enum OwnershipKindEnum
    {
        /// <summary>
        /// A snapshot (<c>snp_</c>).
        /// </summary>
        Snapshot,

        /// <summary>
        /// A backup (<c>bkp_</c>).
        /// </summary>
        Backup
    }
}
