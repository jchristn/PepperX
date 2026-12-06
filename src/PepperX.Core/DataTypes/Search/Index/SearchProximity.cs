namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The slop and in-order check of phrase intersections (<c>is_within_range</c> in RediSearch's
    /// <c>index_result/src/core/proximity.rs</c>).
    /// </summary>
    internal static class SearchProximity
    {
        #region Internal-Methods

        internal static bool IsWithinRange(SearchIndexResult ir, int maxSlop, bool inOrder)
        {
            if (!(ir.Kind == SearchResultKindEnum.Intersection || ir.Kind == SearchResultKindEnum.Union)) return true;
            if (ir.Children.Count <= 1) return true;
            List<OffsetCursor> iters = new List<OffsetCursor>();
            foreach (SearchIndexResult c in ir.Children)
            {
                if (c.HasOffsets()) iters.Add(new OffsetCursor(c.AllOffsets()));
            }
            if (iters.Count <= 1) return true;
            uint slop = maxSlop < 0 ? UInt32.MaxValue : (uint)maxSlop;
            return inOrder ? InOrder(iters, slop) : Unordered(iters, slop);
        }

        #endregion

        #region Private-Methods

        private static bool InOrder(List<OffsetCursor> iters, uint maxSlop)
        {
            int n = iters.Count;
            uint[] positions = new uint[n];
            while (true)
            {
                int span = 0;
                bool overSlop = false;
                for (int i = 0; i < n; i++)
                {
                    uint pos;
                    if (i == 0)
                    {
                        if (!iters[0].Next(out pos)) return false;
                    }
                    else
                    {
                        pos = positions[i];
                    }
                    uint lastPos = i == 0 ? 0u : positions[i - 1];
                    while (pos < lastPos)
                    {
                        if (!iters[i].Next(out pos)) return false;
                    }
                    positions[i] = pos;
                    if (i > 0)
                    {
                        span += (int)pos - (int)lastPos - 1;
                        if (span > 0 && (uint)span > maxSlop)
                        {
                            overSlop = true;
                            break;
                        }
                    }
                }
                if (!overSlop) return true;
            }
        }

        private static bool Unordered(List<OffsetCursor> iters, uint maxSlop)
        {
            int n = iters.Count;
            uint[] positions = new uint[n];
            for (int i = 0; i < n; i++)
            {
                if (!iters[i].Next(out positions[i])) return false;
            }
            uint maxPos = 0;
            for (int i = 0; i < n; i++) if (positions[i] >= maxPos) maxPos = positions[i];
            while (true)
            {
                uint minPos = UInt32.MaxValue;
                int minIdx = 0;
                for (int i = 0; i < n; i++)
                {
                    if (positions[i] < minPos)
                    {
                        minPos = positions[i];
                        minIdx = i;
                    }
                }
                if (minPos != maxPos)
                {
                    int span = (int)maxPos - (int)minPos - (n - 1);
                    if (span < 0 || (uint)span <= maxSlop) return true;
                }
                uint newPos;
                if (!iters[minIdx].Next(out newPos)) break;
                positions[minIdx] = newPos;
                if (newPos > maxPos) maxPos = newPos;
            }
            return false;
        }

        #endregion

        #region Private-Types

        private sealed class OffsetCursor
        {
            private readonly List<int> _Offsets;
            private int _Index = 0;

            internal OffsetCursor(List<int> offsets)
            {
                _Offsets = offsets;
            }

            internal bool Next(out uint value)
            {
                if (_Index >= _Offsets.Count)
                {
                    value = 0;
                    return false;
                }
                value = (uint)_Offsets[_Index++];
                return true;
            }
        }

        #endregion
    }
}
