namespace PepperX.Core.Nfs
{
    using System;
    using OpenNFS.Server;
    using OpenNFS.Server.State;

    /// <summary>
    /// The holder of a conflicting lock as an NFS client can be told about it. The Linux NFSv4.1 client keeps room for an
    /// owner of the length it uses itself, 20 bytes, and turns a longer one in LOCK4denied into EIO instead of EAGAIN. The
    /// owner in a refusal is for information only, so it is shortened. RFC 8881 section 18.10. OpenNFS
    /// shortens it for NFSv4.1 itself, but not for NFSv4.0 and NLM.
    /// </summary>
    internal static class NfsLockHolder
    {
        #region Internal-Members

        /// <summary>
        /// The most bytes of a holder's owner that a refusal names, besides an NFSv4 client ID.
        /// </summary>
        internal const int MaxOwnerBytes = 20;

        #endregion

        #region Private-Members

        private const int _ClientIdBytes = 8;

        private const string _Nfs41Caller = "nfs41:";
        private const string _Nfs4Caller = "nfs4:";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The result of a lock request, with a holder every client can read.
        /// </summary>
        /// <param name="result">The store's result.</param>
        /// <returns>The same result, or a refusal by the same lock with a shorter owner.</returns>
        internal static NfsStateLockResult Readable(NfsStateLockResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            NfsStateLock? held = result.Conflict;
            if (held == null) return result;
            NfsLockOwner owner = Readable(held.Owner);
            if (ReferenceEquals(owner, held.Owner)) return result;
            return NfsStateLockResult.Denied(new NfsStateLock(held.FileKey, held.ClientKey, held.InstanceId, owner, held.Range, held.Exclusive));
        }

        #endregion

        #region Private-Methods

        private static NfsLockOwner Readable(NfsLockOwner owner)
        {
            bool nfs4 = owner.CallerName.StartsWith(_Nfs41Caller, StringComparison.Ordinal) || owner.CallerName.StartsWith(_Nfs4Caller, StringComparison.Ordinal);
            int most = nfs4 ? _ClientIdBytes + MaxOwnerBytes : MaxOwnerBytes;
            if (owner.OwnerHandle.Length <= most) return owner;
            return new NfsLockOwner(owner.CallerName, owner.OwnerHandle.Slice(0, most).ToArray(), owner.ProcessId);
        }

        #endregion
    }
}
