namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Checks the query of a storage list, and cuts a page out of a list that is in memory because a cluster has few such things.
    /// </summary>
    internal static class StorageListPage
    {
        /// <summary>
        /// Refuse what the list cannot do, instead of ignoring it.
        /// </summary>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        internal static void Check(EnumerationQuery query, string collection, bool hasNames)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (!query.Validate(out string? error)) throw new ArgumentException(error);
            Refuse(query.Labels != null, nameof(query.Labels), collection);
            Refuse(query.Tags != null, nameof(query.Tags), collection);
            Refuse(query.Containers != null, nameof(query.Containers), collection);
            Refuse(query.Names != null, nameof(query.Names), collection);
            Refuse(query.ValueTypes != null, nameof(query.ValueTypes), collection);
            Refuse(query.KeyAfter != null, nameof(query.KeyAfter), collection);
            Refuse(query.KeyAtOrAfter != null, nameof(query.KeyAtOrAfter), collection);
            if (hasNames) return;
            Refuse(query.Prefix != null, nameof(query.Prefix), collection);
            Refuse(query.Suffix != null, nameof(query.Suffix), collection);
            if (query.Ordering != EnumerationOrderEnum.CreatedAscending && query.Ordering != EnumerationOrderEnum.CreatedDescending)
                throw new ArgumentException("Ordering " + query.Ordering + " does not apply to " + collection + "; use CreatedAscending or CreatedDescending.");
        }

        /// <summary>
        /// Filter by name and creation time, sort, and cut out the page.
        /// </summary>
        internal static EnumerationResult<T> Of<T>(IEnumerable<T> items, EnumerationQuery query, Func<T, string> idOf, Func<T, string> nameOf, Func<T, DateTime> createdOf, Comparison<T>? order = null)
        {
            DateTime started = DateTime.UtcNow;
            StringComparison comparison = query.CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            List<T> matches = new List<T>();
            foreach (T item in items)
            {
                if (query.Prefix != null && !nameOf(item).StartsWith(query.Prefix, comparison)) continue;
                if (query.Suffix != null && !nameOf(item).EndsWith(query.Suffix, comparison)) continue;
                if (query.CreatedAfterUtc.HasValue && createdOf(item) <= query.CreatedAfterUtc.Value) continue;
                if (query.CreatedBeforeUtc.HasValue && createdOf(item) >= query.CreatedBeforeUtc.Value) continue;
                matches.Add(item);
            }
            bool isByName = query.Ordering == EnumerationOrderEnum.KeyAscending || query.Ordering == EnumerationOrderEnum.KeyDescending;
            int direction = query.Ordering == EnumerationOrderEnum.CreatedAscending || query.Ordering == EnumerationOrderEnum.KeyAscending ? 1 : -1;
            matches.Sort((a, b) =>
            {
                if (order != null)
                {
                    int wanted = order(a, b);
                    if (wanted != 0) return wanted;
                }
                int result = isByName ? String.CompareOrdinal(nameOf(a), nameOf(b)) : createdOf(a).CompareTo(createdOf(b));
                return direction * (result != 0 ? result : String.CompareOrdinal(idOf(a), idOf(b)));
            });

            int start = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                int last = matches.FindIndex(item => idOf(item) == query.ContinuationToken);
                if (last < 0) throw new ArgumentException("ContinuationToken is not one that this list returned, or what it names is gone. Start again without it.");
                start = last + 1;
            }
            List<T> page = start >= matches.Count ? new List<T>() : matches.GetRange(start, Math.Min(query.MaxResults, matches.Count - start));
            int remaining = Math.Max(0, matches.Count - start - page.Count);
            return new EnumerationResult<T>
            {
                StartUtc = started,
                EndUtc = DateTime.UtcNow,
                MaxResults = query.MaxResults,
                TotalRecords = matches.Count,
                RecordsRemaining = remaining,
                EndOfResults = remaining == 0,
                ContinuationToken = remaining == 0 || isByName || order != null ? null : idOf(page[page.Count - 1]),
                Objects = page
            };
        }

        private static void Refuse(bool isSet, string field, string collection)
        {
            if (isSet) throw new ArgumentException(field + " does not apply to " + collection + "; remove it.");
        }
    }
}
