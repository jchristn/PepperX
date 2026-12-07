namespace PepperX.Core.DataTypes.Engine
{
    using System.Collections.Generic;

    /// <summary>
    /// A transaction: commands to run atomically under every key's lock, after checking watched versions (D10;
    /// RESP <c>EXEC</c>, REST and WebSocket <c>Transaction</c>, MCP <c>pepperx_transaction</c>).
    /// </summary>
    public sealed class DataTypeTransactionRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Commands in order.
        /// </summary>
        public List<DataTypeTransactionEntry> Entries { get; set; } = new List<DataTypeTransactionEntry>();

        /// <summary>
        /// Watched keys, or empty.
        /// </summary>
        public List<DataTypeWatch> Watches { get; set; } = new List<DataTypeWatch>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Keys of every entry and watch, without their containers. Engines lock <see cref="GetLockKeys"/> instead.
        /// </summary>
        /// <returns>Keys.</returns>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            foreach (DataTypeTransactionEntry e in Entries) keys.AddRange(e.Command.Keys);
            foreach (DataTypeWatch w in Watches) keys.Add(w.Key);
            return keys;
        }

        /// <summary>
        /// Distinct (container, key) pairs of every entry and every watch: the locks the engine takes before
        /// checking watches and running entries. Engines order them by their own lock value. Destinations in another
        /// container (<c>COPY ... DB</c>, <c>MOVE</c>) are resolved and locked by the engine.
        /// </summary>
        /// <returns>Distinct lock keys in first-seen order.</returns>
        public List<DataTypeLockKey> GetLockKeys()
        {
            HashSet<DataTypeLockKey> set = new HashSet<DataTypeLockKey>();
            List<DataTypeLockKey> list = new List<DataTypeLockKey>();
            foreach (DataTypeTransactionEntry e in Entries)
            {
                foreach (string k in e.Command.Keys)
                {
                    DataTypeLockKey lk = new DataTypeLockKey(e.Context.Container.Id, k);
                    if (set.Add(lk)) list.Add(lk);
                }
            }
            foreach (DataTypeWatch w in Watches)
            {
                DataTypeLockKey lk = new DataTypeLockKey(w.Container.Id, w.Key);
                if (set.Add(lk)) list.Add(lk);
            }
            return list;
        }

        /// <summary>
        /// Containers that a container-wide entry (<c>FLUSHDB</c>, <c>KEYS</c>, <c>SCAN</c>, <c>DBSIZE</c>,
        /// <c>RANDOMKEY</c>) touches; Memory mode takes their gates' write side for the whole transaction (D10).
        /// </summary>
        /// <returns>Distinct container ids.</returns>
        public List<string> GetContainerWideContainerIds()
        {
            List<string> ids = new List<string>();
            foreach (DataTypeTransactionEntry e in Entries)
            {
                if (e.Command.Spec.IsContainerWide && !ids.Contains(e.Context.Container.Id)) ids.Add(e.Context.Container.Id);
            }
            return ids;
        }

        #endregion
    }
}
