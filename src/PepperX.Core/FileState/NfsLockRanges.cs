namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using OpenNFS.Server.State;

    /// <summary>
    /// POSIX arithmetic on the ranges one lock owner holds on one file: a new lock replaces what it covers and joins ranges of
    /// its type that it touches, and an unlock splits what it covers only partly.
    /// </summary>
    public static class NfsLockRanges
    {
        #region Public-Methods

        /// <summary>
        /// The ranges after a lock was granted.
        /// </summary>
        /// <param name="held">The owner's ranges before.</param>
        /// <param name="added">The granted lock.</param>
        /// <returns>New list.</returns>
        public static List<NfsStateLock> With(IEnumerable<NfsStateLock> held, NfsStateLock added)
        {
            List<NfsStateLock> ranges = Without(held, added);
            // The owner's ranges no longer overlap the new one; absorb the touching ranges of the same type, so a run of adjacent
            // locks counts as one range.
            ulong first = added.FirstByte;
            ulong last = added.LastByte;
            bool merged = false;
            for (int index = ranges.Count - 1; index >= 0; index--)
            {
                NfsStateLock range = ranges[index];
                if (range.Exclusive != added.Exclusive) continue;
                bool touchesBelow = range.LastByte != UInt64.MaxValue && range.LastByte + 1UL == first;
                bool touchesAbove = last != UInt64.MaxValue && last + 1UL == range.FirstByte;
                if (!touchesBelow && !touchesAbove) continue;
                first = Math.Min(first, range.FirstByte);
                last = Math.Max(last, range.LastByte);
                ranges.RemoveAt(index);
                merged = true;
            }
            ranges.Add(merged ? added.WithSpan(first, last) : added);
            return ranges;
        }

        /// <summary>
        /// The ranges after an unlock.
        /// </summary>
        /// <param name="held">The owner's ranges before.</param>
        /// <param name="removed">The unlocked range.</param>
        /// <returns>New list.</returns>
        public static List<NfsStateLock> Without(IEnumerable<NfsStateLock> held, NfsStateLock removed)
        {
            ArgumentNullException.ThrowIfNull(held);
            ArgumentNullException.ThrowIfNull(removed);
            List<NfsStateLock> ranges = new List<NfsStateLock>();
            foreach (NfsStateLock range in held)
            {
                if (!range.Overlaps(removed))
                {
                    ranges.Add(range);
                    continue;
                }
                if (range.FirstByte < removed.FirstByte) ranges.Add(range.WithSpan(range.FirstByte, removed.FirstByte - 1UL));
                if (range.LastByte > removed.LastByte) ranges.Add(range.WithSpan(removed.LastByte + 1UL, range.LastByte));
            }
            return ranges;
        }

        #endregion
    }
}
