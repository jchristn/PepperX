namespace PepperX.Core.Database.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Paging over a sorted, filtered list with the PostgreSQL drivers' exact semantics: offset paging with
    /// <c>Skip</c>, or keyset paging after the continuation token (the last identifier) for created orderings;
    /// <c>RecordsRemaining</c> counts what is left after this page within the window, and a token is issued
    /// only when results remain and the ordering is by creation.
    /// </summary>
    /// <typeparam name="T">Item type.</typeparam>
    internal sealed class MemoryPage<T>
    {
        #region Internal-Members

        internal long Total { get; private set; }

        internal long Available { get; private set; }

        internal List<T> Items { get; private set; } = new List<T>();

        #endregion

        #region Internal-Methods

        internal static MemoryPage<T> Build(List<T> sorted, EnumerationQuery query, Func<T, string> idOf)
        {
            MemoryPage<T> page = new MemoryPage<T>();
            page.Total = sorted.Count;
            bool createdOrdered = IsCreatedOrdered(query.Ordering);
            bool useKeyset = !String.IsNullOrEmpty(query.ContinuationToken) && createdOrdered;
            int max = query.MaxResults;

            if (useKeyset)
            {
                string token = query.ContinuationToken!;
                bool descending = query.Ordering == EnumerationOrderEnum.CreatedDescending;
                long available = 0;
                foreach (T item in sorted)
                {
                    int c = String.CompareOrdinal(idOf(item), token);
                    bool after = descending ? c < 0 : c > 0;
                    if (!after) continue;
                    available++;
                    if (page.Items.Count < max) page.Items.Add(item);
                }
                page.Available = available;
            }
            else
            {
                int skip = Math.Max(0, query.Skip);
                page.Available = sorted.Count - (long)skip;
                for (int i = skip; i < sorted.Count && page.Items.Count < max; i++) page.Items.Add(sorted[i]);
            }

            return page;
        }

        internal EnumerationResult<T> ToResult(EnumerationQuery query, Func<T, string> idOf)
        {
            EnumerationResult<T> result = new EnumerationResult<T>
            {
                MaxResults = query.MaxResults,
                TotalRecords = Total,
                Objects = Items
            };

            long remaining = Available - Items.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = Items.Count < query.MaxResults || remaining <= 0;
            if (!result.EndOfResults && IsCreatedOrdered(query.Ordering) && Items.Count > 0)
                result.ContinuationToken = idOf(Items[Items.Count - 1]);
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        internal static bool IsCreatedOrdered(EnumerationOrderEnum ordering)
        {
            return ordering == EnumerationOrderEnum.CreatedAscending || ordering == EnumerationOrderEnum.CreatedDescending;
        }

        #endregion
    }
}
