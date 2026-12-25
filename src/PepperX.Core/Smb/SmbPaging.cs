namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Pages a list of SMB shares or accounts ordered by name ignoring case. The continuation token is the last name returned.
    /// </summary>
    public static class SmbPaging
    {
        /// <summary>
        /// One page of <paramref name="items"/>.
        /// </summary>
        /// <typeparam name="T">Item type.</typeparam>
        /// <param name="items">Every matching item.</param>
        /// <param name="nameOf">The item's name.</param>
        /// <param name="query">Query: <c>MaxResults</c>, <c>Skip</c>, <c>ContinuationToken</c>, <c>Prefix</c>.</param>
        /// <returns>The page.</returns>
        public static EnumerationResult<T> Page<T>(List<T> items, Func<T, string> nameOf, EnumerationQuery query)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(nameOf);
            ArgumentNullException.ThrowIfNull(query);
            List<T> matching = new List<T>();
            foreach (T item in items)
            {
                if (query.Prefix != null && !nameOf(item).StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                matching.Add(item);
            }
            matching.Sort((a, b) =>
            {
                int folded = String.Compare(nameOf(a), nameOf(b), StringComparison.OrdinalIgnoreCase);
                return folded != 0 ? folded : String.CompareOrdinal(nameOf(a), nameOf(b));
            });

            int start = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                start = 0;
                while (start < matching.Count && String.Compare(nameOf(matching[start]), query.ContinuationToken, StringComparison.OrdinalIgnoreCase) <= 0) start++;
            }

            EnumerationResult<T> result = new EnumerationResult<T> { MaxResults = query.MaxResults };
            int end = Math.Min(matching.Count, start + query.MaxResults);
            for (int i = start; i < end; i++) result.Objects.Add(matching[i]);
            bool more = end < matching.Count;
            result.EndOfResults = !more;
            result.ContinuationToken = more && result.Objects.Count > 0 ? nameOf(result.Objects[result.Objects.Count - 1]) : null;
            result.TotalRecords = matching.Count;
            result.RecordsRemaining = Math.Max(0, matching.Count - end);
            result.EndUtc = DateTime.UtcNow;
            return result;
        }
    }
}
