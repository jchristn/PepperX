namespace PepperX.Core.Nfs
{
    using System.Collections.Generic;
    using OpenNFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Who an NFS request acts as after the export's squash (F10): the AUTH_SYS uid, gid, and supplementary groups, or the
    /// export's anonymous ids for AUTH_NONE and squashed callers.
    /// </summary>
    internal sealed class NfsCallerIdentity
    {
        #region Internal-Members

        /// <summary>
        /// The uid 0 that passes every permission check.
        /// </summary>
        internal const long RootId = 0;

        /// <summary>
        /// Effective uid.
        /// </summary>
        internal long Uid { get; }

        /// <summary>
        /// Effective primary gid.
        /// </summary>
        internal long Gid { get; }

        /// <summary>
        /// True for uid 0.
        /// </summary>
        internal bool IsRoot
        {
            get
            {
                return Uid == RootId;
            }
        }

        /// <summary>
        /// The identity of a request the host made itself (no caller): root.
        /// </summary>
        internal static NfsCallerIdentity Host { get; } = new NfsCallerIdentity(RootId, RootId, new HashSet<long>());

        #endregion

        #region Private-Members

        private readonly HashSet<long> _Groups;

        #endregion

        #region Constructors-and-Factories

        private NfsCallerIdentity(long uid, long gid, HashSet<long> groups)
        {
            Uid = uid;
            Gid = gid;
            _Groups = groups;
            _Groups.Add(gid);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The identity a caller acts as in an export.
        /// </summary>
        /// <param name="caller">Caller, or null for a host request.</param>
        /// <param name="export">Export.</param>
        /// <returns>Identity.</returns>
        internal static NfsCallerIdentity Of(NfsCallerContext? caller, NfsExport export)
        {
            if (caller == null) return Host;
            NfsAuthSysCredential? sys = caller.AuthSys;
            if (sys == null || export.Squash == NfsSquashEnum.All)
                return new NfsCallerIdentity(export.AnonymousUid, export.AnonymousGid, new HashSet<long>());
            if (export.Squash == NfsSquashEnum.Root && sys.Uid == RootId)
                return new NfsCallerIdentity(export.AnonymousUid, export.AnonymousGid, new HashSet<long>());
            HashSet<long> groups = new HashSet<long>();
            foreach (uint gid in sys.AuxiliaryGids)
            {
                // Root squash maps group 0 as well, as knfsd does.
                if (export.Squash == NfsSquashEnum.Root && gid == RootId) groups.Add(export.AnonymousGid);
                else groups.Add(gid);
            }
            long primary = export.Squash == NfsSquashEnum.Root && sys.Gid == RootId ? export.AnonymousGid : sys.Gid;
            return new NfsCallerIdentity(sys.Uid, primary, groups);
        }

        /// <summary>
        /// Whether the identity is in a group (its primary gid or a supplementary one).
        /// </summary>
        /// <param name="gid">Group.</param>
        /// <returns>True when a member.</returns>
        internal bool InGroup(long gid)
        {
            return _Groups.Contains(gid);
        }

        #endregion
    }
}
