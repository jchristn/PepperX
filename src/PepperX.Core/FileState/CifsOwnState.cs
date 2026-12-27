namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using OpenCIFS.Server;

    /// <summary>
    /// What one SMB instance outside the cluster holds on a file, to replace what it held before.
    /// </summary>
    public sealed class CifsOwnState
    {
        #region Public-Members

        /// <summary>
        /// Version of the state the decision was made on.
        /// </summary>
        public long Version { get; }

        /// <summary>
        /// The instance's opens; all name the instance.
        /// </summary>
        public IReadOnlyList<OpenCifsSharedOpen> Opens { get; }

        /// <summary>
        /// The locks of those opens.
        /// </summary>
        public IReadOnlyList<OpenCifsSharedByteRangeLock> Locks { get; }

        /// <summary>
        /// The file is marked for deletion.
        /// </summary>
        public bool DeletePending { get; }

        /// <summary>
        /// Who marked it, kept when the mark is new.
        /// </summary>
        public string? DeleteBy { get; }

        /// <summary>
        /// Whether the change took or released locks and left the opens as they were, which is a LOCK request. Known once the
        /// change was compared with the current state.
        /// </summary>
        public bool ChangesLocksOnly { get; private set; } = false;

        /// <summary>
        /// Who opened the file, by open ID, where the instance said so.
        /// </summary>
        public Dictionary<string, string> ClientNames { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="version">Version of the state the decision was made on.</param>
        /// <param name="opens">The instance's opens.</param>
        /// <param name="locks">Their locks.</param>
        /// <param name="deletePending">Marked for deletion.</param>
        /// <param name="deleteBy">Who marked it.</param>
        /// <exception cref="ArgumentNullException">When a list is null.</exception>
        public CifsOwnState(long version, IReadOnlyList<OpenCifsSharedOpen> opens, IReadOnlyList<OpenCifsSharedByteRangeLock> locks, bool deletePending, string? deleteBy)
        {
            Version = version;
            Opens = opens ?? throw new ArgumentNullException(nameof(opens));
            Locks = locks ?? throw new ArgumentNullException(nameof(locks));
            DeletePending = deletePending;
            DeleteBy = deleteBy;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The whole state of the file with this instance's part replaced.
        /// </summary>
        /// <param name="current">The current state, without locks of another protocol.</param>
        /// <param name="instanceId">The instance.</param>
        /// <returns>New state; the locks kept are the same objects.</returns>
        internal OpenCifsSharedFileState Over(OpenCifsSharedFileState current, string instanceId)
        {
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            HashSet<string> others = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> mine = new HashSet<string>(StringComparer.Ordinal);
            foreach (OpenCifsSharedOpen open in current.Opens)
            {
                if (String.Equals(open.InstanceId, instanceId, StringComparison.Ordinal)) continue;
                opens.Add(open);
                others.Add(open.OpenId);
            }
            foreach (OpenCifsSharedOpen open in Opens)
            {
                if (!String.Equals(open.InstanceId, instanceId, StringComparison.Ordinal)) throw new ArgumentException("An open names another instance.");
                if (others.Contains(open.OpenId) || !mine.Add(open.OpenId)) throw new ArgumentException("Open ID '" + open.OpenId + "' is in use.");
                opens.Add(open);
            }

            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            List<OpenCifsSharedByteRangeLock> before = new List<OpenCifsSharedByteRangeLock>();
            foreach (OpenCifsSharedByteRangeLock held in current.Locks)
            {
                if (others.Contains(held.OwnerOpenId)) locks.Add(held);
                else before.Add(held);
            }
            foreach (OpenCifsSharedByteRangeLock held in Locks)
            {
                if (!mine.Contains(held.OwnerOpenId)) throw new ArgumentException("A lock names an open the instance does not hold.");
                int known = before.FindIndex(b => b.Offset == held.Offset && b.Length == held.Length && b.IsExclusive == held.IsExclusive && String.Equals(b.OwnerOpenId, held.OwnerOpenId, StringComparison.Ordinal));
                locks.Add(known >= 0 ? before[known] : held);
                if (known >= 0) before.RemoveAt(known);
            }
            // As for a controller's own clients: only a change of how many there are.
            ChangesLocksOnly = opens.Count == current.Opens.Count && locks.Count != current.Locks.Count;
            return new OpenCifsSharedFileState(current.Key, current.Version, opens, locks, DeletePending);
        }

        /// <summary>
        /// Whether an added open or lock conflicts with what other instances hold, so the decision was not the caller's to make.
        /// </summary>
        /// <param name="current">The current state.</param>
        /// <param name="next">The state after.</param>
        /// <returns>True when one does.</returns>
        internal static bool Overreaches(OpenCifsSharedFileState current, OpenCifsSharedFileState next)
        {
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            FileStateAcrossProtocols.Added(current, next, locks, opens);
            if (FileStateAcrossProtocols.Conflicts(locks, new List<OpenCifsSharedByteRangeLock>(current.Locks))) return true;
            foreach (OpenCifsSharedOpen added in opens)
            {
                uint access = FileStateAcrossProtocols.AccessOf(added);
                if (access == 0U) continue;
                foreach (OpenCifsSharedOpen held in current.Opens)
                {
                    uint uses = FileStateAcrossProtocols.AccessOf(held);
                    if (uses != 0U && ((access & ~held.ShareAccess & 7U) != 0U || (uses & ~added.ShareAccess & 7U) != 0U)) return true;
                }
            }
            return false;
        }

        #endregion
    }
}
