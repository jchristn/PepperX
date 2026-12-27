namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// Piece-list arithmetic (archive/FILE_PROTOCOLS_PLAN.md FP1.3): place new pieces over a list, and cut a list to a size. Pieces
    /// stay ordered by object offset and never overlap; a gap is a hole. A piece that is cut keeps its extent and loses its
    /// checksum (OQ7), which covered the whole piece. Thread safe (stateless).
    /// </summary>
    public static class PieceList
    {
        #region Public-Methods

        /// <summary>
        /// Place pieces over a list: every byte the new pieces cover comes from them, every other byte from the list.
        /// </summary>
        /// <param name="existing">Current pieces, ordered.</param>
        /// <param name="placed">New pieces, ordered and contiguous or not, all within one range.</param>
        /// <returns>The new list, ordered.</returns>
        public static List<ContentPiece> Overlay(IReadOnlyList<ContentPiece> existing, IReadOnlyList<ContentPiece> placed)
        {
            if (existing == null) throw new ArgumentNullException(nameof(existing));
            if (placed == null) throw new ArgumentNullException(nameof(placed));
            List<ContentPiece> result = new List<ContentPiece>(existing.Count + placed.Count);
            if (placed.Count == 0)
            {
                foreach (ContentPiece piece in existing) result.Add(piece.Clone());
                return result;
            }
            long start = placed[0].ObjectOffset;
            long end = placed[placed.Count - 1].ObjectEnd;
            foreach (ContentPiece piece in existing)
            {
                if (piece.ObjectEnd <= start || piece.ObjectOffset >= end)
                {
                    result.Add(piece.Clone());
                    continue;
                }
                if (piece.ObjectOffset < start) result.Add(Slice(piece, piece.ObjectOffset, start));
                if (piece.ObjectEnd > end) result.Add(Slice(piece, end, piece.ObjectEnd));
            }
            foreach (ContentPiece piece in placed) result.Add(piece.Clone());
            result.Sort(CompareOffsets);
            return result;
        }

        /// <summary>
        /// Cut a list to a size: pieces past it go, a piece across it is cut. Growing needs nothing (the tail is a hole).
        /// </summary>
        /// <param name="existing">Current pieces, ordered.</param>
        /// <param name="size">New size, zero or greater.</param>
        /// <returns>The new list, ordered.</returns>
        public static List<ContentPiece> Truncate(IReadOnlyList<ContentPiece> existing, long size)
        {
            if (existing == null) throw new ArgumentNullException(nameof(existing));
            if (size < 0) throw new ArgumentOutOfRangeException(nameof(size));
            List<ContentPiece> result = new List<ContentPiece>(existing.Count);
            foreach (ContentPiece piece in existing)
            {
                if (piece.ObjectOffset >= size) break;
                result.Add(piece.ObjectEnd <= size ? piece.Clone() : Slice(piece, piece.ObjectOffset, size));
            }
            return result;
        }

        /// <summary>
        /// Turn a range into a hole: pieces inside it go, and pieces across its edges are trimmed.
        /// </summary>
        /// <param name="existing">Pieces in object order.</param>
        /// <param name="start">First byte of the hole.</param>
        /// <param name="end">Byte just past the hole.</param>
        /// <returns>The new list.</returns>
        public static List<ContentPiece> Punch(IReadOnlyList<ContentPiece> existing, long start, long end)
        {
            if (existing == null) throw new ArgumentNullException(nameof(existing));
            List<ContentPiece> result = new List<ContentPiece>(existing.Count + 1);
            if (end <= start)
            {
                foreach (ContentPiece piece in existing) result.Add(piece.Clone());
                return result;
            }
            foreach (ContentPiece piece in existing)
            {
                if (piece.ObjectEnd <= start || piece.ObjectOffset >= end)
                {
                    result.Add(piece.Clone());
                    continue;
                }
                if (piece.ObjectOffset < start) result.Add(Slice(piece, piece.ObjectOffset, start));
                if (piece.ObjectEnd > end) result.Add(Slice(piece, end, piece.ObjectEnd));
            }
            return result;
        }

        /// <summary>
        /// The pieces covering a range, trimmed to it, with object offsets moved by a delta (a server-side copy places a
        /// source range at another offset).
        /// </summary>
        /// <param name="existing">Pieces in object order.</param>
        /// <param name="start">First byte of the range.</param>
        /// <param name="end">Byte just past the range.</param>
        /// <param name="delta">Added to each object offset.</param>
        /// <returns>The pieces; holes in the range stay holes.</returns>
        public static List<ContentPiece> Range(IReadOnlyList<ContentPiece> existing, long start, long end, long delta)
        {
            if (existing == null) throw new ArgumentNullException(nameof(existing));
            List<ContentPiece> result = new List<ContentPiece>();
            foreach (ContentPiece piece in existing)
            {
                if (piece.ObjectEnd <= start || piece.ObjectOffset >= end) continue;
                ContentPiece slice = Slice(piece, Math.Max(piece.ObjectOffset, start), Math.Min(piece.ObjectEnd, end));
                if (slice.ObjectOffset == piece.ObjectOffset && slice.Length == piece.Length) slice.Crc32c = piece.Crc32c;
                slice.ObjectOffset += delta;
                result.Add(slice);
            }
            return result;
        }

        #endregion

        #region Private-Methods

        private static ContentPiece Slice(ContentPiece piece, long from, long to)
        {
            ContentPiece slice = piece.Clone();
            slice.ExtentOffset = piece.ExtentOffset + (from - piece.ObjectOffset);
            slice.ObjectOffset = from;
            slice.Length = to - from;
            slice.Crc32c = null;
            return slice;
        }

        private static int CompareOffsets(ContentPiece a, ContentPiece b)
        {
            return a.ObjectOffset.CompareTo(b.ObjectOffset);
        }

        #endregion
    }
}
