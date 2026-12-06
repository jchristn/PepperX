namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;

    /// <summary>
    /// The aggregation cursors of one container (<c>FT.AGGREGATE ... WITHCURSOR</c>, <c>FT.CURSOR READ/DEL/GC</c>):
    /// random positive ids, idle expiry, and the per-index open-cursor limit. Cursors live on the node that opened
    /// them, as they live on the shard in Redis.
    /// </summary>
    internal sealed class SearchCursorTable
    {
        #region Private-Members

        private readonly object _Sync = new object();
        private readonly Dictionary<long, SearchCursor> _Cursors = new Dictionary<long, SearchCursor>();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Register a cursor and give it an id.
        /// </summary>
        /// <param name="cursor">Cursor.</param>
        /// <returns>False when the index already has its limit of open cursors.</returns>
        internal bool Add(SearchCursor cursor)
        {
            lock (_Sync)
            {
                CollectLocked(DateTime.UtcNow);
                int open = 0;
                foreach (SearchCursor c in _Cursors.Values) if (String.Equals(c.IndexName, cursor.IndexName, StringComparison.Ordinal)) open++;
                if (open >= SearchConfiguration.IndexCursorLimit) return false;
                long id;
                do
                {
                    id = RandomNumberGenerator.GetInt32(1, Int32.MaxValue) * 1000L + RandomNumberGenerator.GetInt32(0, 1000);
                }
                while (_Cursors.ContainsKey(id));
                cursor.Id = id;
                cursor.LastAccessUtc = DateTime.UtcNow;
                _Cursors[id] = cursor;
                return true;
            }
        }

        /// <summary>
        /// Take a cursor for reading (null when missing, expired, or of another index).
        /// </summary>
        /// <param name="id">Cursor id.</param>
        /// <param name="indexName">Index name.</param>
        /// <returns>Cursor or null.</returns>
        internal SearchCursor? Take(long id, string indexName)
        {
            lock (_Sync)
            {
                CollectLocked(DateTime.UtcNow);
                SearchCursor? c;
                if (!_Cursors.TryGetValue(id, out c) || c.InUse || !String.Equals(c.IndexName, indexName, StringComparison.Ordinal)) return null;
                c.InUse = true;
                return c;
            }
        }

        /// <summary>
        /// Return a cursor after a read: removed when exhausted, otherwise kept with a fresh access time.
        /// </summary>
        /// <param name="cursor">Cursor.</param>
        /// <param name="exhausted">Whether no rows remain.</param>
        internal void Release(SearchCursor cursor, bool exhausted)
        {
            lock (_Sync)
            {
                cursor.InUse = false;
                cursor.LastAccessUtc = DateTime.UtcNow;
                if (exhausted) _Cursors.Remove(cursor.Id);
            }
        }

        /// <summary>
        /// Delete a cursor.
        /// </summary>
        /// <param name="id">Cursor id.</param>
        /// <param name="indexName">Index name.</param>
        /// <returns>True when it existed.</returns>
        internal bool Delete(long id, string indexName)
        {
            lock (_Sync)
            {
                CollectLocked(DateTime.UtcNow);
                SearchCursor? c;
                if (!_Cursors.TryGetValue(id, out c) || !String.Equals(c.IndexName, indexName, StringComparison.Ordinal)) return false;
                _Cursors.Remove(id);
                return true;
            }
        }

        /// <summary>
        /// Drop every cursor of an index.
        /// </summary>
        /// <param name="indexName">Index name.</param>
        internal void DropIndex(string indexName)
        {
            lock (_Sync)
            {
                List<long> ids = new List<long>();
                foreach (KeyValuePair<long, SearchCursor> kv in _Cursors) if (String.Equals(kv.Value.IndexName, indexName, StringComparison.Ordinal)) ids.Add(kv.Key);
                foreach (long id in ids) _Cursors.Remove(id);
            }
        }

        /// <summary>
        /// Collect idle cursors.
        /// </summary>
        /// <returns>The number collected, or -1 when none had expired (as <c>FT.CURSOR GC</c> replies).</returns>
        internal long Collect()
        {
            lock (_Sync)
            {
                int n = CollectLocked(DateTime.UtcNow);
                return n == 0 ? -1 : n;
            }
        }

        /// <summary>
        /// Open cursors of an index and in total.
        /// </summary>
        /// <param name="indexName">Index name.</param>
        /// <param name="forIndex">Open cursors of the index.</param>
        /// <returns>Open cursors in total.</returns>
        internal int Count(string indexName, out int forIndex)
        {
            lock (_Sync)
            {
                forIndex = 0;
                foreach (SearchCursor c in _Cursors.Values) if (String.Equals(c.IndexName, indexName, StringComparison.Ordinal)) forIndex++;
                return _Cursors.Count;
            }
        }

        #endregion

        #region Private-Methods

        private int CollectLocked(DateTime now)
        {
            List<long> expired = new List<long>();
            foreach (KeyValuePair<long, SearchCursor> kv in _Cursors)
            {
                if (!kv.Value.InUse && (now - kv.Value.LastAccessUtc).TotalMilliseconds > kv.Value.MaxIdleMs) expired.Add(kv.Key);
            }
            foreach (long id in expired) _Cursors.Remove(id);
            return expired.Count;
        }

        #endregion
    }
}
