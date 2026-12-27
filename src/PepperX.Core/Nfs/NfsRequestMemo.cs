namespace PepperX.Core.Nfs
{
    using System.Collections.Generic;

    /// <summary>
    /// The objects read while one RPC is answered (FP7). OpenNFS asks for an object several times in one: its attributes, its owner, the
    /// caller's rights, and the operation itself. It belongs to the caller context of that RPC, so no other RPC and no other caller sees
    /// it, and it is emptied by whatever changes something or may have waited for somebody else's change.
    /// </summary>
    internal sealed class NfsRequestMemo
    {
        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<(string ContainerId, long ObjectId), NfsObjectRecord> _Records = new Dictionary<(string ContainerId, long ObjectId), NfsObjectRecord>();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// An object read before.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>The record, or null.</returns>
        internal NfsObjectRecord? Get(string containerId, long objectId)
        {
            lock (_Lock) return _Records.GetValueOrDefault((containerId, objectId));
        }

        /// <summary>
        /// Keep an object that was just read.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="record">Record.</param>
        internal void Put(string containerId, NfsObjectRecord record)
        {
            lock (_Lock) _Records[(containerId, record.Entry.ObjectId)] = record;
        }

        /// <summary>
        /// Forget everything.
        /// </summary>
        internal void Clear()
        {
            lock (_Lock) _Records.Clear();
        }

        #endregion
    }
}
