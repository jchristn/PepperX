namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// What both engines share around <see cref="JsonOperations"/> (D28): the document size cap
    /// (<c>Storage.MaxJsonDocumentBytes</c>) and its error, the growth estimate a Memory-mode write reserves before it
    /// runs, and the per-key collapse of <see cref="JsonCommandResult.Changes"/> the engines store.
    /// </summary>
    public static class JsonEngineSupport
    {
        #region Public-Members

        /// <summary>
        /// The error for a write whose resulting document's canonical text is larger than
        /// <c>Storage.MaxJsonDocumentBytes</c>. RedisJSON has no such cap; the text follows Redis's
        /// <c>proto-max-bulk-len</c> error. Nothing is stored when it is raised.
        /// </summary>
        public const string DocumentTooLargeError = "ERR JSON document exceeds maximum allowed size (Storage.MaxJsonDocumentBytes)";

        /// <summary>
        /// The default document cap (64 MiB), as <c>Storage.MaxJsonDocumentBytes</c> defaults.
        /// </summary>
        public const long DefaultMaxDocumentBytes = 67108864L;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The bytes of JSON text a write request carries (values, operands), used to estimate how much a document can
        /// grow before the write runs. Reads and pure removals return 0.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Bytes.</returns>
        public static long ArgumentBytes(DataTypeRequest request)
        {
            switch (request)
            {
                case JsonSetRequest set: return set.Value.LongLength;
                case JsonMergeRequest merge: return merge.Value.LongLength;
                case JsonStrAppendRequest append: return append.Value.LongLength;
                case JsonNumberRequest number: return number.Operand.LongLength;
                case JsonMSetRequest mset:
                    {
                        long total = 0;
                        foreach (JsonMSetEntry e in mset.Entries) total += e.Value.LongLength;
                        return total;
                    }
                case JsonArrAppendRequest arrAppend: return Sum(arrAppend.Values);
                case JsonArrInsertRequest arrInsert: return Sum(arrInsert.Values);
                default: return 0;
            }
        }

        /// <summary>
        /// The last change of each key, in the order the keys first appear (the last entry for a key holds its final
        /// document, <see cref="JsonDocumentChange"/>).
        /// </summary>
        /// <param name="changes">Changes in event order.</param>
        /// <returns>One change per key.</returns>
        public static List<JsonDocumentChange> FinalChanges(IReadOnlyList<JsonDocumentChange> changes)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            List<JsonDocumentChange> final = new List<JsonDocumentChange>(changes.Count);
            Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (JsonDocumentChange change in changes)
            {
                int at;
                if (index.TryGetValue(change.Key, out at))
                {
                    final[at] = change;
                    continue;
                }
                index[change.Key] = final.Count;
                final.Add(change);
            }
            return final;
        }

        #endregion

        #region Private-Methods

        private static long Sum(List<byte[]> values)
        {
            long total = 0;
            foreach (byte[] v in values) total += v.LongLength;
            return total;
        }

        #endregion
    }
}
